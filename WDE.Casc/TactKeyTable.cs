using System.Buffers.Binary;
using System.Globalization;
using WDE.Casc.Internal;

namespace WDE.Casc;

/// <summary>The keys of the encrypted parts of files, by the name of the key (a number of 8 bytes).
/// Looking a key up takes no lock; adding a key makes a new copy of the table.</summary>
public sealed class TactKeyTable
{
    private sealed class Snapshot
    {
        public readonly int[] Slots; // index of the key + 1, or 0 for a free slot
        public readonly ulong[] Names;
        public readonly ulong[] Keys; // two numbers for each key
        public readonly int Count;

        public Snapshot(ulong[] names, ulong[] keys, int count)
        {
            Names = names;
            Keys = keys;
            Count = count;
            int capacity = 16;
            while (capacity < count * 2)
                capacity *= 2;
            Slots = new int[capacity];
            for (int i = 0; i < count; i++)
            {
                int slot = Hash(names[i]) & (capacity - 1);
                while (Slots[slot] != 0)
                    slot = (slot + 1) & (capacity - 1);
                Slots[slot] = i + 1;
            }
        }

        public int Find(ulong name)
        {
            int mask = Slots.Length - 1;
            int slot = Hash(name) & mask;
            while (true)
            {
                int index = Slots[slot];
                if (index == 0)
                    return -1;
                if (Names[index - 1] == name)
                    return index - 1;
                slot = (slot + 1) & mask;
            }
        }

        private static int Hash(ulong name) => (int)((name * 0x9E3779B97F4A7C15UL) >> 33);
    }

    private readonly object writeLock = new();
    private volatile Snapshot snapshot;

    /// <summary>Makes a table with the keys which are known for every storage.</summary>
    public TactKeyTable() : this(true) { }

    /// <summary>Makes a table, with the well known keys or empty.</summary>
    public TactKeyTable(bool withKnownKeys)
    {
        if (withKnownKeys)
        {
            var known = KnownTactKeys.Table;
            int count = known.Length / 3;
            var names = new ulong[count];
            var keys = new ulong[count * 2];
            for (int i = 0; i < count; i++)
            {
                names[i] = known[i * 3];
                keys[i * 2] = known[i * 3 + 1];
                keys[i * 2 + 1] = known[i * 3 + 2];
            }
            snapshot = new Snapshot(names, keys, count);
        }
        else
            snapshot = new Snapshot([], [], 0);
    }

    private ulong lastMissingKey;
    private int missingKeyCount;

    /// <summary>The name of the last key which a file needed and the table did not have. Zero: none so far.</summary>
    public ulong LastMissingKey => Volatile.Read(ref lastMissingKey);

    /// <summary>How many times a frame of a file could not be decrypted (and was read as zeros).</summary>
    public int MissingKeyCount => Volatile.Read(ref missingKeyCount);

    internal void ReportMissing(ulong keyName)
    {
        Volatile.Write(ref lastMissingKey, keyName);
        Interlocked.Increment(ref missingKeyCount);
    }

    /// <summary>How many keys the table has.</summary>
    public int Count => snapshot.Count;

    /// <summary>Writes the names of the keys of the table. Returns how many were written.</summary>
    public int CopyKeyNames(Span<ulong> destination)
    {
        var current = snapshot;
        int count = Math.Min(current.Count, destination.Length);
        current.Names.AsSpan(0, count).CopyTo(destination);
        return count;
    }

    /// <summary>Is there a key of this name.</summary>
    public bool Contains(ulong keyName) => snapshot.Find(keyName) >= 0;

    /// <summary>Gives the key of this name as its 16 bytes.</summary>
    public bool TryGetKey(ulong keyName, Span<byte> key)
    {
        if (!TryGetKey(keyName, out var low, out var high))
            return false;
        BinaryPrimitives.WriteUInt64LittleEndian(key, low);
        BinaryPrimitives.WriteUInt64LittleEndian(key.Slice(8), high);
        return true;
    }

    internal bool TryGetKey(ulong keyName, out ulong low, out ulong high)
    {
        var current = snapshot;
        int index = current.Find(keyName);
        if (index < 0)
        {
            low = high = 0;
            return false;
        }
        low = current.Keys[index * 2];
        high = current.Keys[index * 2 + 1];
        return true;
    }

    /// <summary>Adds a key (16 bytes), or replaces the key of this name.</summary>
    public void AddKey(ulong keyName, ReadOnlySpan<byte> key)
    {
        if (key.Length != 16)
            throw new ArgumentException("A key has 16 bytes", nameof(key));
        AddKey(keyName, BinaryPrimitives.ReadUInt64LittleEndian(key), BinaryPrimitives.ReadUInt64LittleEndian(key.Slice(8)));
    }

    internal void AddKey(ulong keyName, ulong low, ulong high)
    {
        lock (writeLock)
        {
            var current = snapshot;
            int index = current.Find(keyName);
            if (index >= 0)
            {
                if (current.Keys[index * 2] == low && current.Keys[index * 2 + 1] == high)
                    return;
                var replaced = (ulong[])current.Keys.Clone();
                replaced[index * 2] = low;
                replaced[index * 2 + 1] = high;
                snapshot = new Snapshot(current.Names, replaced, current.Count);
                return;
            }

            var names = new ulong[current.Count + 1];
            var keys = new ulong[(current.Count + 1) * 2];
            current.Names.AsSpan(0, current.Count).CopyTo(names);
            current.Keys.AsSpan(0, current.Count * 2).CopyTo(keys);
            names[current.Count] = keyName;
            keys[current.Count * 2] = low;
            keys[current.Count * 2 + 1] = high;
            snapshot = new Snapshot(names, keys, current.Count + 1);
        }
    }

    /// <summary>Adds many keys at once: one copy of the table is made for all of them.</summary>
    internal void AddKeys(ReadOnlySpan<ulong> namesAndKeys)
    {
        int added = namesAndKeys.Length / 3;
        if (added == 0)
            return;
        lock (writeLock)
        {
            var current = snapshot;
            var names = new ulong[current.Count + added];
            var keys = new ulong[(current.Count + added) * 2];
            current.Names.AsSpan(0, current.Count).CopyTo(names);
            current.Keys.AsSpan(0, current.Count * 2).CopyTo(keys);
            int count = current.Count;
            for (int i = 0; i < added; i++)
            {
                ulong name = namesAndKeys[i * 3];
                int index = current.Find(name);
                if (index < 0)
                {
                    // the same name can come twice in one batch
                    for (int j = current.Count; j < count && index < 0; j++)
                        if (names[j] == name)
                            index = j;
                }
                if (index < 0)
                    names[index = count++] = name;
                keys[index * 2] = namesAndKeys[i * 3 + 1];
                keys[index * 2 + 1] = namesAndKeys[i * 3 + 2];
            }
            snapshot = new Snapshot(names, keys, count);
        }
    }

    /// <summary>Adds keys from a text: on each line the name of a key (16 hexadecimal digits) and the key (32 digits),
    /// with spaces, "=" or ";" between them. A "key-" before the name (as in a key ring file) and lines which are
    /// not keys are skipped. Returns how many keys were read.</summary>
    public int AddKeysFromText(ReadOnlySpan<char> text)
    {
        var batch = new List<ulong>();
        foreach (var range in text.SplitAny('\n', '\r'))
        {
            var line = text[range].Trim();
            if (line.StartsWith("key-", StringComparison.OrdinalIgnoreCase))
                line = line.Slice(4);
            if (line.Length < 16 + 1 + 32)
                continue;
            if (!ulong.TryParse(line.Slice(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var name))
                continue;
            var rest = line.Slice(16).TrimStart(" \t=;:,");
            if (rest.Length < 32 || !CascKey.TryParse(rest.Slice(0, 32), out var key))
                continue;
            batch.Add(name);
            batch.Add(key.Low);
            batch.Add(key.High);
        }
        AddKeys(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch));
        return batch.Count / 3;
    }
}
