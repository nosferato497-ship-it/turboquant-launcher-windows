using System.Text;

internal static class GgufArchitecture
{
    private const uint StringType = 8;
    private const uint ArrayType = 9;

    public static string? Read(string path)
    {
        if (!File.Exists(path))
            return null;

        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        try
        {
            if (reader.ReadUInt32() != 0x46554747 || reader.ReadUInt32() is not (2 or 3))
                return null;

            _ = reader.ReadUInt64(); // Tensor count
            ulong metadataCount = reader.ReadUInt64();
            for (ulong index = 0; index < metadataCount; index++)
            {
                string key = ReadString(reader);
                uint type = reader.ReadUInt32();
                if (key == "general.architecture")
                    return type == StringType ? ReadString(reader) : null;

                if (type == ArrayType)
                {
                    uint elementType = reader.ReadUInt32();
                    ulong count = reader.ReadUInt64();
                    if (elementType == StringType)
                    {
                        for (ulong element = 0; element < count; element++)
                            Skip(reader, reader.ReadUInt64());
                    }
                    else
                    {
                        Skip(reader, checked(count * ScalarSize(elementType)));
                    }
                }
                else
                {
                    Skip(reader, type == StringType ? reader.ReadUInt64() : ScalarSize(type));
                }
            }
        }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException or OverflowException)
        {
            return null;
        }

        return null;
    }

    private static string ReadString(BinaryReader reader)
    {
        ulong length = reader.ReadUInt64();
        if (length > 4096 || length > (ulong)(reader.BaseStream.Length - reader.BaseStream.Position))
            throw new InvalidDataException("Invalid GGUF metadata string length.");

        return Encoding.UTF8.GetString(reader.ReadBytes((int)length));
    }

    private static void Skip(BinaryReader reader, ulong length)
    {
        Stream stream = reader.BaseStream;
        if (length > (ulong)(stream.Length - stream.Position))
            throw new EndOfStreamException();

        stream.Seek((long)length, SeekOrigin.Current);
    }

    private static ulong ScalarSize(uint type) => type switch
    {
        0 or 1 or 7 => 1,
        2 or 3 => 2,
        4 or 5 or 6 => 4,
        10 or 11 or 12 => 8,
        _ => throw new InvalidDataException("Unsupported GGUF metadata type.")
    };
}
