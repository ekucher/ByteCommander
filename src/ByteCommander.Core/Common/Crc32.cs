namespace ByteCommander.Core.Common;

/// <summary>Контрольна сума CRC-32, якою ZIP і 7z захищають дані кожного запису.</summary>
public sealed class Crc32
{
    static readonly uint[] Table = BuildTable();
    uint state = 0xFFFFFFFF;

    /// <summary>Сума прочитаного досі.</summary>
    public uint Value => ~state;

    /// <summary>Додає порцію даних.</summary>
    public void Append(ReadOnlySpan<byte> data)
    {
        uint c = state;
        // По 8 байтів за крок (slicing-by-8): помітно швидше за побайтний обхід.
        while (data.Length >= 8)
        {
            uint low = c ^ System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
            uint high = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            c = Table[7 * 256 + (low & 0xFF)] ^ Table[6 * 256 + ((low >> 8) & 0xFF)]
              ^ Table[5 * 256 + ((low >> 16) & 0xFF)] ^ Table[4 * 256 + (low >> 24)]
              ^ Table[3 * 256 + (high & 0xFF)] ^ Table[2 * 256 + ((high >> 8) & 0xFF)]
              ^ Table[256 + ((high >> 16) & 0xFF)] ^ Table[high >> 24];
            data = data[8..];
        }
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        state = c;
    }

    static uint[] BuildTable()
    {
        var t = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        for (int i = 256; i < t.Length; i++) t[i] = t[t[i - 256] & 0xFF] ^ (t[i - 256] >> 8);
        return t;
    }
}
