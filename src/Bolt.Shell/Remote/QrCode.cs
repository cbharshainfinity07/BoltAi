using System.Text;

namespace Bolt.Shell.Remote;

/// <summary>A small QR code maker (ISO/IEC 18004: bytes, error correction M, up to 106 characters): enough for one web address.</summary>
public static class QrCode
{
    // per version 1..6: error correction bytes per block, blocks, data bytes per block
    static readonly (int Ec, int Blocks, int Data)[] Sizes = [(10, 1, 16), (16, 1, 28), (26, 1, 44), (18, 2, 32), (24, 2, 43), (16, 4, 27)];

    /// <summary>[row, column], true = dark; without the white border it needs around it (4 wide). Null if the text is too long.</summary>
    public static bool[,]? Make(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int v = Array.FindIndex(Sizes, s => s.Blocks * s.Data - 2 >= bytes.Length) + 1;
        if (v == 0) return null;
        var (ec, blocks, per) = Sizes[v - 1];

        // the bits: "bytes" mode, the length, the text, then filling
        var bits = new List<bool>();
        void Put(int value, int n) { for (int i = n - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0); }
        Put(4, 4); Put(bytes.Length, 8);
        foreach (byte b in bytes) Put(b, 8);
        Put(0, 4);
        for (int pad = 0xEC; bits.Count < blocks * per * 8; pad ^= 0xEC ^ 0x11) Put(pad, 8);
        var data = Enumerable.Range(0, blocks * per).Select(i => (byte)Enumerable.Range(0, 8).Aggregate(0, (a, k) => a << 1 | (bits[i * 8 + k] ? 1 : 0))).ToArray();

        // blocks with their error correction, one byte of each in turn
        var d = Enumerable.Range(0, blocks).Select(b => data[(b * per)..((b + 1) * per)]).ToArray();
        var e = d.Select(x => Correction(x, ec)).ToArray();
        var all = Enumerable.Range(0, per).SelectMany(i => d.Select(x => x[i])).Concat(Enumerable.Range(0, ec).SelectMany(i => e.Select(x => x[i]))).ToArray();

        int n = 17 + 4 * v;
        var dark = new bool[n, n];
        var used = new bool[n, n];
        void Set(int r, int c, bool on) { if (r < 0 || c < 0 || r >= n || c >= n) return; dark[r, c] = on; used[r, c] = true; }
        void Finder(int r, int c)
        {
            for (int y = -1; y <= 7; y++)
                for (int x = -1; x <= 7; x++)
                    Set(r + y, c + x, y is >= 0 and <= 6 && x is >= 0 and <= 6 && (y is 0 or 6 || x is 0 or 6 || (y is >= 2 and <= 4 && x is >= 2 and <= 4)));
        }
        Finder(0, 0); Finder(0, n - 7); Finder(n - 7, 0);
        if (v > 1)
            for (int y = -2; y <= 2; y++)
                for (int x = -2; x <= 2; x++) Set(n - 7 + y, n - 7 + x, Math.Max(Math.Abs(y), Math.Abs(x)) != 1);
        for (int i = 8; i < n - 8; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        void Format(int mask)
        {
            int f = mask, rest = f << 10;                              // error correction M is 00
            for (int i = 14; i >= 10; i--) if ((rest >> i & 1) != 0) rest ^= 0x537 << (i - 10);
            f = (f << 10 | rest) ^ 0x5412;
            bool Bit(int i) => (f >> i & 1) != 0;
            for (int i = 0; i <= 5; i++) Set(i, 8, Bit(i));
            Set(7, 8, Bit(6)); Set(8, 8, Bit(7)); Set(8, 7, Bit(8));
            for (int i = 9; i < 15; i++) Set(8, 14 - i, Bit(i));
            for (int i = 0; i < 8; i++) Set(8, n - 1 - i, Bit(i));
            for (int i = 8; i < 15; i++) Set(n - 15 + i, 8, Bit(i));
            Set(n - 8, 8, true);
        }
        Format(0);

        // the bytes go up and down in columns two wide, from the right
        int at = 0;
        for (int right = n - 1; right > 0; right -= 2)
        {
            if (right == 6) right = 5;
            bool up = (right + 1 & 2) == 0;
            for (int k = 0; k < n; k++)
                for (int c = right; c > right - 2; c--)
                {
                    int r = up ? n - 1 - k : k;
                    if (used[r, c]) continue;
                    dark[r, c] = at < all.Length * 8 && (all[at / 8] >> (7 - at % 8) & 1) != 0;
                    at++;
                }
        }

        // the mask that leaves the fewest confusing patterns
        void Mask(int m)
        {
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                    if (!used[r, c]) dark[r, c] ^= m switch
                    {
                        0 => (r + c) % 2 == 0, 1 => r % 2 == 0, 2 => c % 3 == 0, 3 => (r + c) % 3 == 0, 4 => (r / 2 + c / 3) % 2 == 0,
                        5 => r * c % 2 + r * c % 3 == 0, 6 => (r * c % 2 + r * c % 3) % 2 == 0, _ => ((r + c) % 2 + r * c % 3) % 2 == 0,
                    };
        }
        int best = 0, least = int.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            Mask(m); Format(m);
            int p = Confusing(dark, n);
            if (p < least) (best, least) = (m, p);
            Mask(m);
        }
        Mask(best); Format(best);
        return dark;
    }

    static int Confusing(bool[,] q, int n)
    {
        int p = 0, on = 0;
        for (int a = 0; a < n; a++)
            foreach (bool turned in (bool[])[false, true])
            {
                bool At(int i) => turned ? q[i, a] : q[a, i];
                int run = 1, seen = 0;
                for (int i = 0; i < n; i++)
                {
                    if (!turned && At(i)) on++;
                    if (i > 0 && At(i) == At(i - 1)) { if (++run == 5) p += 3; else if (run > 5) p++; } else run = 1;
                    seen = (seen << 1 | (At(i) ? 1 : 0)) & 0x7FF;
                    if (i >= 10 && seen is 0b10111010000 or 0b00001011101) p += 40;       // looks like a corner square
                }
            }
        for (int r = 1; r < n; r++)
            for (int c = 1; c < n; c++)
                if (q[r, c] == q[r - 1, c] && q[r, c] == q[r, c - 1] && q[r, c] == q[r - 1, c - 1]) p += 3;
        return p + Math.Abs(on * 100 / (n * n) - 50) / 5 * 10;
    }

    /// <summary>Reed-Solomon over GF(256), polynomial 0x11D.</summary>
    static byte[] Correction(byte[] data, int count)
    {
        static byte Times(int a, int b) { int z = 0; for (int i = 7; i >= 0; i--) { z = z << 1 ^ (z >> 7) * 0x11D; z ^= (b >> i & 1) * a; } return (byte)z; }
        var g = new byte[count];
        g[^1] = 1;
        for (int i = 0, root = 1; i < count; i++, root = Times(root, 2))
            for (int j = 0; j < count; j++) { g[j] = Times(g[j], root); if (j + 1 < count) g[j] ^= g[j + 1]; }
        var rest = new byte[count];
        foreach (byte b in data)
        {
            int f = b ^ rest[0];
            Array.Copy(rest, 1, rest, 0, count - 1); rest[^1] = 0;
            for (int j = 0; j < count; j++) rest[j] ^= Times(g[j], f);
        }
        return rest;
    }
}
