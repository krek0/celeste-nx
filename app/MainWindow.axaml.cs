using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace CelesteNX.App;

public sealed partial class MainWindow : Window {
    private const string GameHint = "The folder of the game: the one with Celeste.exe in it.",
        FmodHint = "fmodstudioapi11014android.tar.gz: FMOD Studio API 1.10.14 for Android. The site asks for a free account.",
        OutputHint = "Your SD card, or any folder: you then copy the folder \"switch\" to the card.";
    private static readonly IBrush good = Brush.Parse("#A8E6A1"), bad = Brush.Parse("#FF9C9C"), plain = Brush.Parse("#C9BEDD");
    private readonly bool bundledFmod = Engine.HasBundledFmodBeside();
    private string? game, fmod, output;
    private bool detected;
    private CancellationTokenSource? working;

    public MainWindow() {
        InitializeComponent();
        Refresh();
        Opened += async (_, _) => {
            var (found, problem) = await Task.Run(Game.Find);
            if (game != null) return;
            game = found; detected = found != null; Refresh();
            if (problem != null) Say(problem, bad);
        };
        Closing += (_, e) => {
            if (working == null) return;
            // Let it stop and clean up first.
            e.Cancel = true;
            working.Cancel();
        };
    }

    private void Refresh() {
        void Row(TextBlock text, string? chosen, string hint) { text.Text = chosen ?? hint; text.Foreground = chosen != null ? good : plain; }
        Row(GameText, game, GameHint); Row(FmodText, fmod, FmodHint); Row(OutputText, output, OutputHint);
        GameFound.IsVisible = detected;
        FmodRow.IsVisible = !bundledFmod;
        FmodLink.IsVisible = !bundledFmod && fmod == null;
        OutputTitle.Text = bundledFmod ? "2.  Where to put the result" : "3.  Where to put the result";
        bool hasSaves = game != null && Directory.Exists(Path.Combine(game, "Saves")) && Directory.EnumerateFiles(Path.Combine(game, "Saves"), "*.celeste").Any();
        SavesRow.IsVisible = hasSaves;
        if (!hasSaves) ImportSavesCheck.IsChecked = false;
        Choices.IsEnabled = working == null;
        Go.Content = working == null ? "Build" : "Stop";
        Go.IsEnabled = working != null || (game != null && (bundledFmod || fmod != null) && output != null);
        Bar.IsVisible = working != null;
    }

    private void Say(string text, IBrush? color = null) { Message.Text = text; Message.Foreground = color ?? Brushes.White; }

    private async Task<string?> File(string title, params string[] patterns) {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = [new FilePickerFileType(patterns[0]) { Patterns = patterns }] });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private async Task<string?> Folder(string title) {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    // Each choice is checked as soon as it is chosen.
    private async Task Try(Button button, Action check, Action keep) {
        button.IsEnabled = false; Say("Checking...");
        try { await Task.Run(check); keep(); Say(""); }
        catch (Problem e) { Say(e.Message, bad); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, bad); }
        button.IsEnabled = true; Refresh();
    }

    private async void ChooseGame(object? sender, RoutedEventArgs e) {
        if (await Folder("The folder of Celeste") is { } path) await Try(GameButton, () => _ = new Game(path), () => { game = path; detected = false; });
    }
    private async void ChooseFmod(object? sender, RoutedEventArgs e) {
        if (await File("FMOD for Android", "*.tar.gz") is { } path) await Try(FmodButton, () => Fmod.Check(path), () => fmod = path);
    }
    private async void ChooseOutput(object? sender, RoutedEventArgs e) {
        if (await Folder("Where to put the folder \"switch\"") is { } path) { output = path; Say(""); Refresh(); }
    }

    private async void Build(object? sender, RoutedEventArgs e) {
        if (working != null) { working.Cancel(); Go.IsEnabled = false; Say("Stopping..."); return; }
        using var cancel = working = new CancellationTokenSource();
        Bar.Value = 0; Refresh();
        var steps = new Steps(step => Dispatcher.UIThread.Post(() => { if (working != null && !cancel.IsCancellationRequested) { Bar.Value = step.Done; Say(step.Text); } }));
        string text; IBrush color = bad;
        try {
            bool importSaves = SavesRow.IsVisible && ImportSavesCheck.IsChecked == true;
            var maker = new Maker(new Engine(Engine.Beside), game!, bundledFmod ? null : fmod, output!, null, steps, importSaves);
            await Task.Run(() => maker.Run(cancel.Token));
            text = $"Done. Copy the folder \"switch\" to your SD card if it is not already there, then start Celeste NX from the homebrew menu. Mods go in switch/celeste-nx/Mods.";
            color = good;
        } catch (OperationCanceledException) { text = "Stopped."; color = plain; }
        catch (Problem p) { text = p.Message; }
        catch (IOException p) { text = $"A file could not be written: {p.Message}"; }
        catch (Exception p) { text = p.ToString(); }
        working = null; Refresh(); Say(text, color);
    }
}
