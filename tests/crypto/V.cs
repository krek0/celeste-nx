// AES and MD5 of the console (AesCipher.Libnx.cs) against those of the computer, on random messages cut anywhere.
using System.Security.Cryptography;

static class V {
    static int Main() {
        Random dice = new(5);
        int wrong = 0, cases = 0;
        Dictionary<string, int> kinds = [];
        void Bad(string kind) { wrong++; kinds[kind] = kinds.GetValueOrDefault(kind) + 1; }
        for (; cases < 24000; cases++) {
            byte[] key = new byte[16 + 8 * dice.Next(3)], iv = new byte[16];
            dice.NextBytes(key); dice.NextBytes(iv);
            CipherMode mode = new[] { CipherMode.ECB, CipherMode.CBC, CipherMode.CFB }[dice.Next(3)];
            int feedback = mode == CipherMode.CFB ? dice.Next(2) == 0 ? 1 : 16 : 0, step = feedback == 1 ? 1 : 16;
            byte[] plain = new byte[step * dice.Next(1, 40)];
            dice.NextBytes(plain);
            using Aes real = Aes.Create();
            real.Key = key; real.IV = iv; real.Mode = mode; real.Padding = PaddingMode.None;
            if (feedback > 0) real.FeedbackSize = 8 * feedback;
            byte[] secret;
            using (ICryptoTransform t = real.CreateEncryptor()) secret = t.TransformFinalBlock(plain, 0, plain.Length);
            using AesCipher close = new(mode, key, mode == CipherMode.ECB ? default : iv, 16, step, feedback, true), open = new(mode, key, mode == CipherMode.ECB ? default : iv, 16, step, feedback, false);
            // Twice: the second message starts again from the beginning.
            for (int again = 0; again < 2; again++) {
                if (!Cut(close, plain, step, dice).AsSpan().SequenceEqual(secret)) Bad($"closing {mode} {8 * feedback}, key of {8 * key.Length}, message {again}");
                if (!Cut(open, secret, step, dice).AsSpan().SequenceEqual(plain)) Bad($"opening {mode} {8 * feedback}, key of {8 * key.Length}, message {again}");
            }
        }
        int hashes = 0;
        for (; hashes < 20000; hashes++) {
            byte[] data = new byte[dice.Next(hashes < 300 ? hashes + 1 : 2000)];
            dice.NextBytes(data);
            if (!Md5Message.Hash(data).AsSpan().SequenceEqual(MD5.HashData(data))) Bad("MD5");
        }
        Console.WriteLine($"{cases} messages with AES, {hashes} with MD5, {wrong} wrong");
        foreach (var kind in kinds.OrderBy(k => k.Key)) Console.WriteLine($"WRONG {kind.Value} times: {kind.Key}");
        return wrong == 0 ? 0 : 1;
    }

    static byte[] Cut(AesCipher cipher, byte[] data, int step, Random dice) {
        byte[] result = (byte[]) data.Clone();   // in place, as the class of .NET allows
        int at = 0;
        while (dice.Next(3) > 0) {
            int size = step * dice.Next((data.Length - at) / step + 1);
            cipher.Transform(result.AsSpan(at, size), result.AsSpan(at, size)); at += size;
        }
        cipher.TransformFinal(result.AsSpan(at), result.AsSpan(at));
        return result;
    }
}
