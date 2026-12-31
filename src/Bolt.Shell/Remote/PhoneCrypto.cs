using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Bolt.Shell.Remote;

/// <summary>
/// The PC's half of the locked connection to a phone; phone/page/link.js is the other half and explains it. Every connection has its own
/// keys (ECDH P-256 plus the phone's own key), so the relay can't read, change, replay or make up messages.
/// </summary>
public sealed class PhoneCrypto : IDisposable
{
    const string Name = "bolt-phone-1";
    const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";      // no 0/O or 1/I

    readonly AesGcm _in, _out;
    uint _got, _sent;

    PhoneCrypto(byte[] inKey, byte[] outKey) { _in = new AesGcm(inKey, 16); _out = new AesGcm(outKey, 16); }

    public static string NewCode() => string.Join('-', Enumerable.Range(0, 3).Select(_ => RandomNumberGenerator.GetString(Letters, 4)));

    /// <summary>A room's name at the relay is the hash of a secret: phones know the name, only this PC can show the secret.</summary>
    public static string RoomName(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)).AsSpan(0, 16));

    /// <summary>The pairing code gives the meeting room's secret and the key; slow on purpose.</summary>
    public static (string RoomSecret, byte[] Key) FromCode(string code)
    {
        string tidy = new([.. code.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        var bits = Rfc2898DeriveBytes.Pbkdf2(tidy, Encoding.UTF8.GetBytes(Name + " pair"), 200_000, HashAlgorithmName.SHA256, 48);
        return (Convert.ToHexStringLower(bits.AsSpan(0, 16)), bits[16..]);
    }

    /// <summary>Answers a phone's greeting: our own greeting to send back, and the keys for this connection.</summary>
    public static (PhoneCrypto Keys, string PublicKey, string Random) Agree(string device, byte[] phoneKey, string theirPublic, string theirRandom)
    {
        byte[] ePhone = Convert.FromBase64String(theirPublic), nPhone = Convert.FromBase64String(theirRandom);
        if (ePhone.Length != 65 || ePhone[0] != 4 || nPhone.Length != 16) throw new CryptographicException("bad greeting");
        using var mine = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var theirs = ECDiffieHellman.Create(new ECParameters          // refuses a point that isn't on the curve
        {
            Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = ePhone[1..33], Y = ePhone[33..] },
        });
        byte[] z = mine.DeriveRawSecretAgreement(theirs.PublicKey);
        var q = mine.ExportParameters(false).Q;
        byte[] ePc = [4, .. q.X!, .. q.Y!], nPc = RandomNumberGenerator.GetBytes(16);
        byte[] salt = SHA256.HashData([.. Encoding.UTF8.GetBytes($"{Name}\n{device}\n"), .. ePhone, .. nPhone, .. ePc, .. nPc]);
        byte[] both = HMACSHA256.HashData(phoneKey, z);
        byte[] bits = HKDF.DeriveKey(HashAlgorithmName.SHA256, both, 64, salt, Encoding.UTF8.GetBytes(Name + " keys"));
        CryptographicOperations.ZeroMemory(z);
        return (new PhoneCrypto(bits[..32], bits[32..]), Convert.ToBase64String(ePc), Convert.ToBase64String(nPc));
    }

    /// <summary>Opens the next message. Throws if it was changed, repeated, left out, or made with another key.</summary>
    public string Open(uint counter, string scrambled)
    {
        if (counter != _got) throw new CryptographicException("out of order");
        byte[] x = Convert.FromBase64String(scrambled);
        if (x.Length < 16) throw new CryptographicException("too short");
        var plain = new byte[x.Length - 16];
        _in.Decrypt(Nonce(counter), x.AsSpan(0, plain.Length), x.AsSpan(plain.Length), plain);
        _got++;
        return Encoding.UTF8.GetString(plain);
    }

    public (uint Counter, string Scrambled) Lock(string text) => Lock(Encoding.UTF8.GetBytes(text));

    /// <summary>Text starts with "{"; anything else is a picture (PhoneScreen).</summary>
    public (uint Counter, string Scrambled) Lock(byte[] plain)
    {
        var x = new byte[plain.Length + 16];
        uint c = _sent++;
        _out.Encrypt(Nonce(c), plain, x.AsSpan(0, plain.Length), x.AsSpan(plain.Length));
        return (c, Convert.ToBase64String(x));
    }

    static byte[] Nonce(uint counter) { var iv = new byte[12]; BinaryPrimitives.WriteUInt32BigEndian(iv.AsSpan(8), counter); return iv; }

    public static (string Salt, string Hash) HashPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(Pin(pin, salt)));
    }

    public static bool PinIs(string pin, string salt, string hash) =>
        CryptographicOperations.FixedTimeEquals(Pin(pin, Convert.FromBase64String(salt)), Convert.FromBase64String(hash));

    static byte[] Pin(string pin, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(pin, salt, 200_000, HashAlgorithmName.SHA256, 32);

    public void Dispose() { _in.Dispose(); _out.Dispose(); }
}
