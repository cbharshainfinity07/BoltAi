using System.Text.Json;
using Bolt.Shell.Core;

namespace Bolt.Shell.Remote;

/// <summary>A phone that may control Bolt. Its key and the PIN's hash are kept encrypted for this Windows account (<see cref="Secrets"/>).</summary>
public sealed record Phone(string Id, string Name, string Key, string PinSalt, string PinHash, DateTime Added)
{
    /// <summary>Wrong PINs in a row; at <see cref="Phones.MaxWrong"/> the phone is removed. Saved, so a restart doesn't give new tries.</summary>
    public int Wrong { get; init; }
}

public static class Phones
{
    public const int Max = 5, MaxWrong = 5;
    const string SecretName = "phones", RoomName = "phone-room";
    static readonly object Gate = new();
    static List<Phone>? _all;

    public static event Action? Changed;

    public static IReadOnlyList<Phone> All()
    {
        lock (Gate)
        {
            if (_all is not null) return [.. _all];
            try { _all = [.. (JsonSerializer.Deserialize<List<Phone?>>(Secrets.Load(SecretName) ?? "[]") ?? []).OfType<Phone>()]; }
            catch (JsonException) { _all = []; }
            return [.. _all];
        }
    }

    public static Phone? Find(string id) => All().FirstOrDefault(p => p.Id == id);

    public static void Put(Phone phone) => Save(l => { l.RemoveAll(p => p.Id == phone.Id); l.Add(phone); });

    public static void Remove(string id) => Save(l => l.RemoveAll(p => p.Id == id));

    static void Save(Action<List<Phone>> change)
    {
        lock (Gate)
        {
            All();
            change(_all!);
            Secrets.Save(SecretName, _all!.Count == 0 ? null : JsonSerializer.Serialize(_all));
        }
        Changed?.Invoke();
    }

    /// <summary>The secret behind this PC's room at the relay (<see cref="PhoneCrypto.RoomName"/>): a long random number, made once.</summary>
    public static string RoomSecret()
    {
        if (Secrets.Load(RoomName) is { Length: 32 } room) return room;
        room = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        Secrets.Save(RoomName, room);
        return room;
    }
}
