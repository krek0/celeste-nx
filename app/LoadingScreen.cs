using System.Buffers.Binary;
using System.Text;
using System.Xml.Linq;

namespace CelesteNX.App;

/// <summary>loading.bin, the picture and the letters of the loading screen (see host/loading.c), and the icon. Made of the images of the player's own game.</summary>
internal sealed class LoadingScreen {
    private const int Width = 1280, Height = 720;
    private static readonly int[] sizes = [34, 40, 24];
    private readonly Game game;
    private readonly byte[] places;
    private readonly Picture gui, logo, view;

    public LoadingScreen(Game game) {
        this.game = game;
        places = game.Read("Content/Graphics/Atlases/Gui.meta");
        gui = Load("Gui0");
        short[] at = Place("\u0004logo");
        logo = gui.Crop(at[0], at[1], at[2], at[3]);
        view = View();
    }

    private Picture Load(string name) => Picture.Read(game.Read($"Content/Graphics/Atlases/{name}.data"));

    // X, Y, WIDTH, HEIGHT in the image, OFFSET and full size.
    private short[] Place(string name) {
        int at = places.AsSpan().IndexOf(Encoding.ASCII.GetBytes(name)) + name.Length;
        return Enumerable.Range(0, 8).Select(i => BinaryPrimitives.ReadInt16LittleEndian(places.AsSpan(at + i * 2))).ToArray();
    }

    private Picture View() {
        // The last picture of the summit, without the characters.
        Picture view = Load("SummitEnd/00").Fit(Width).Crop(0, 0, Width, Height);
        view.Put(Load("SummitEnd/01a").Fit(Width), 0, 0);
        Picture layer = Load("SummitEnd/04").Fit(Width);
        view.Put(layer, 0, Height - layer.Height - 40);
        view.Put(Load("SummitEnd/05").Fit(1250), 60, 150);
        layer = Load("SummitEnd/12").Fit(Width);
        view.Put(layer, 0, Height - layer.Height + 110);
        view.Put(Load("SummitEnd/08").Fit(760).Mirror(), Width - 690, Height - 430);
        return view;
    }

    public Picture Icon() {
        Picture icon = view.Crop(300, 0, Height, Height).Fit(256), title = logo.Fit(168);
        icon.Put(title, 12, 12);
        for (int i = 3; i < icon.Pixels.Length; i += 4) icon.Pixels[i] = 255;
        return icon;
    }

    public byte[] Make() {
        Picture view = this.view.Crop(0, 0, Width, Height);
        // Darker at the bottom, so that the words are easy to read on any part of it.
        var shade = new Picture(Width, Height);
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
            new byte[] { 18, 10, 34, (byte) (215 * Math.Clamp((y - 430) / 170.0, 0, 1)) }.CopyTo(shade.Pixels, (y * Width + x) * 4);
        view.Put(shade, 0, 0);
        view.Put(logo.Fit(430), 76, 70);
        for (int i = 3; i < view.Pixels.Length; i += 4) view.Pixels[i] = 255;

        short[] font = Place("renogare64_0");
        Picture page = gui.Crop(font[0] + font[4], font[1] + font[5], font[6], font[7]);
        for (int y = 0; y < page.Height; y++) for (int x = 0; x < page.Width; x++)
            if (x < -font[4] || y < -font[5] || x >= font[2] - font[4] || y >= font[3] - font[5]) page.Pixels[(y * page.Width + x) * 4 + 3] = 0;
        var letters = XDocument.Load(new MemoryStream(game.Read("Content/Dialog/Fonts/renogare64.fnt"))).Descendants("char").ToDictionary(c => (int) c.Attribute("id")!);

        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        var shapes = new MemoryStream();
        writer.Write("CLOAD1\0\0"u8);
        foreach (int size in sizes) for (int c = 32; c < 128; c++) {
            if (c == 127 || !letters.TryGetValue(c, out XElement? letter)) { writer.Write(new byte[16]); continue; }
            int Get(string name) => (int) letter.Attribute(name)!;
            double scale = size / 64.0;
            Picture shape = page.Crop(Get("x"), Get("y"), Get("width"), Get("height"));
            // Only the opacity counts.
            for (int i = 0; i < shape.Pixels.Length; i += 4) shape.Pixels[i] = shape.Pixels[i + 1] = shape.Pixels[i + 2] = 255;
            if (shape.Width > 0 && shape.Height > 0) shape = shape.Resize(Math.Max(1, (int) Math.Round(shape.Width * scale)), Math.Max(1, (int) Math.Round(shape.Height * scale)));
            else shape = new Picture(1, 1);
            writer.Write((ushort) shape.Width); writer.Write((ushort) shape.Height);
            writer.Write((short) Math.Round(Get("xoffset") * scale)); writer.Write((short) Math.Round(Get("yoffset") * scale));
            writer.Write((ushort) Math.Round(Get("xadvance") * scale)); writer.Write((ushort) 0);
            writer.Write((uint) shapes.Length);
            for (int i = 3; i < shape.Pixels.Length; i += 4) shapes.WriteByte(shape.Pixels[i]);
        }
        writer.Write((uint) shapes.Length);
        writer.Write(shapes.ToArray());
        writer.Write(view.Pixels);
        return file.ToArray();
    }
}
