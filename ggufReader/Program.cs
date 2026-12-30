
using System.Text;

// GGUF is a single-file format for a quantized or unquantized model.
// This reader demonstrates the file layout: header, metadata key/value pairs,
// tensor descriptors, and the aligned tensor data section.

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: ggufreader <model.gguf>");
    return 1;
}

try
{
    var model = GgufReader.Read(args[0]);

    Console.WriteLine($"GGUF version: {model.Version}");
    Console.WriteLine($"Metadata entries: {model.Metadata.Count}");
    Console.WriteLine($"Tensor count: {model.Tensors.Count}");
    Console.WriteLine($"Tensor data starts at: {model.TensorDataOffset}");
    Console.WriteLine();

    Console.WriteLine("METADATA");
    foreach (var (key, value) in model.Metadata)
    {
        string display = value is Array a
            ? $"Array[{a.Length}]"
            : value?.ToString() ?? "null";

        Console.WriteLine($"  {key}: {display}");
    }

    Console.WriteLine();
    Console.WriteLine("TENSORS");

    foreach (var tensor in model.Tensors)
    {
        Console.WriteLine(
            $"  {tensor.Name,-45} " +
            $"[{string.Join(", ", tensor.Dimensions)}] " +
            $"type={tensor.Type} " +
            $"offset={tensor.AbsoluteOffset}");
    }

    return 0;
}
catch (Exception ex) when (
    ex is IOException or
    InvalidDataException or
    NotSupportedException or
    OverflowException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

// GGUF tensor descriptors contain names and dimensions, plus a type and an
// offset relative to the start of the tensor data section. The absolute offset
// is useful when locating the bytes in the file.
public sealed record GgufTensor(
    string Name,
    ulong[] Dimensions,
    uint Type,
    ulong RelativeOffset,
    long AbsoluteOffset);

public sealed record GgufModel(
    uint Version,
    Dictionary<string, object> Metadata,
    List<GgufTensor> Tensors,
    long TensorDataOffset);

// Metadata values have explicitly encoded types. This enum describes the
// primitive and container types used in the GGUF metadata section.
public enum GgufValueType : uint
{
    UInt8 = 0,
    Int8 = 1,
    UInt16 = 2,
    Int16 = 3,
    UInt32 = 4,
    Int32 = 5,
    Float32 = 6,
    Bool = 7,
    String = 8,
    Array = 9,
    UInt64 = 10,
    Int64 = 11,
    Float64 = 12
}

public static class GgufReader
{
    private const int MaxStringBytes = 64 * 1024 * 1024;
    private const int MaxArrayItems = 10_000_000;
    private const int MaxMetadataDepth = 16;

    public static GgufModel Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(
            stream, Encoding.UTF8, leaveOpen: true);

        // The GGUF header begins with the four-byte magic "GGUF", followed by
        // a format version and the counts of tensors and metadata entries.
        // Numeric fields in GGUF v3 are encoded little-endian.
        byte[] magic = reader.ReadBytes(4);

        if (!magic.AsSpan().SequenceEqual("GGUF"u8))
            throw new InvalidDataException("Invalid GGUF magic.");

        uint version = reader.ReadUInt32();

        if (version != 3)
            throw new NotSupportedException(
                $"GGUF version {version} is not supported.");

        ulong tensorCount = reader.ReadUInt64();
        ulong metadataCount = reader.ReadUInt64();

        // The counts tell us how much metadata and how many tensor descriptors
        // follow this header before the tensor data begins.

        // These limits protect this simplistic reader from
        // unbounded allocations from malformed input.
        if (tensorCount > 1_000_000 ||
            metadataCount > 1_000_000)
            throw new InvalidDataException(
                "Unreasonable GGUF entry count.");

        // Each metadata entry is a GGUF string key followed by a typed value.
        // Metadata is model information, for example architecture, vocabulary,
        // context length, and tensor alignment. It does not contain tensor weights.
        var metadata = new Dictionary<string, object>();

        for (ulong i = 0; i < metadataCount; i++)
        {
            string key = ReadString(reader);

            var type = (GgufValueType)reader.ReadUInt32();
            object rvalue = ReadValue(reader, type, 0);

            if (!metadata.TryAdd(key, rvalue))
                throw new InvalidDataException(
                    $"Duplicate metadata key: {key}");
        }

        // Tensor descriptors identify each weight tensor before the raw data.
        // GGUF stores the name as a string, dimensions from fastest-varying to
        // slowest-varying, an encoded tensor type, and a relative tensor offset.
        var descriptors = new List<(
            string Name,
            ulong[] Dimensions,
            uint Type,
            ulong Offset)>();

        for (ulong i = 0; i < tensorCount; i++)
        {
            string name = ReadString(reader);
            uint dimensionCount = reader.ReadUInt32();

            if (dimensionCount == 0 || dimensionCount > 16)
                throw new InvalidDataException(
                    $"Invalid dimension count: {dimensionCount}");

            var dimensions = new ulong[(int)dimensionCount];

            for (int d = 0; d < dimensions.Length; d++)
                dimensions[d] = reader.ReadUInt64();

            // The type is a GGUF tensor type ID (F32, F16, quantized block types,
            // and others). It determines the byte layout of this tensor's data.
            uint type = reader.ReadUInt32();

            // This offset is relative to the beginning of the tensor data section,
            // not an absolute byte position in the file.
            ulong offset = reader.ReadUInt64();

            descriptors.Add((name, dimensions, type, offset));
        }

        // Tensor storage starts after an alignment boundary. general.alignment
        // is normally a metadata value such as 32 bytes; GGUF may otherwise
        // rely on the reader's default alignment of 32.
        uint alignment = 32;

        if (metadata.TryGetValue("general.alignment", out var value))
        {
            if (value is not uint configuredAlignment)
                throw new InvalidDataException(
                    "general.alignment must be UInt32.");

            alignment = configuredAlignment;
        }

        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
            throw new InvalidDataException(
                "Alignment must be a power of two.");

        // Position the reader at the first aligned offset after the descriptors.
        // Tensor relative offsets are measured from this point.
        long position = stream.Position;
        long alignedPosition = checked(
            (position + (long)alignment - 1) &
            ~((long)alignment - 1));

        if (alignedPosition > stream.Length)
            throw new InvalidDataException(
                "Tensor data section exceeds file length.");

        var tensors = new List<GgufTensor>(descriptors.Count);
        var names = new HashSet<string>();

        // Convert every descriptor's relative offset into an absolute file
        // position. For GGUF v3, tensor offsets share the base, dimensions, and
        // tensor type from the descriptor, and the bytes are appended with padding.
        foreach (var descriptor in descriptors)
        {
            if (!names.Add(descriptor.Name))
                throw new InvalidDataException(
                    $"Duplicate tensor: {descriptor.Name}");

            long absoluteOffset = checked(
                alignedPosition + checked((long)descriptor.Offset));

            if (descriptor.Offset % alignment != 0 ||
                absoluteOffset >= stream.Length)
                throw new InvalidDataException(
                    $"Invalid tensor offset: {descriptor.Name}");

            tensors.Add(new GgufTensor(
                descriptor.Name,
                descriptor.Dimensions,
                descriptor.Type,
                descriptor.Offset,
                absoluteOffset));
        }

        return new GgufModel(
            version,
            metadata,
            tensors,
            alignedPosition);
    }

    // GGUF strings encode a 64-bit byte length first, then exactly that many
    // UTF-8 bytes. The length is byte count, not character count.
    private static string ReadString(BinaryReader reader)
    {
        ulong length = reader.ReadUInt64();

        if (length > MaxStringBytes)
            throw new InvalidDataException(
                $"GGUF string too large: {length}");

        byte[] bytes = reader.ReadBytes((int)length);

        if ((ulong)bytes.Length != length)
            throw new EndOfStreamException();

        return new UTF8Encoding(false, true).GetString(bytes);
    }

    // Metadata values use a type ID followed by a type-specific payload.
    // Arrays use one shared element type and no nested-array payload structure.
    private static object ReadValue(
        BinaryReader reader,
        GgufValueType type,
        int depth)
    {
        return type switch
        {
            GgufValueType.UInt8 => reader.ReadByte(),
            GgufValueType.Int8 => reader.ReadSByte(),
            GgufValueType.UInt16 => reader.ReadUInt16(),
            GgufValueType.Int16 => reader.ReadInt16(),
            GgufValueType.UInt32 => reader.ReadUInt32(),
            GgufValueType.Int32 => reader.ReadInt32(),
            GgufValueType.Float32 => reader.ReadSingle(),
            GgufValueType.Bool => ReadBool(reader),
            GgufValueType.String => ReadString(reader),
            GgufValueType.UInt64 => reader.ReadUInt64(),
            GgufValueType.Int64 => reader.ReadInt64(),
            GgufValueType.Float64 => reader.ReadDouble(),
            GgufValueType.Array => ReadArray(reader, depth),
            _ => throw new NotSupportedException(
                $"Unknown GGUF metadata type: {(uint)type}")
        };
    }

    private static bool ReadBool(BinaryReader reader)
    {
        byte value = reader.ReadByte();

        if (value > 1)
            throw new InvalidDataException(
                "Invalid GGUF boolean.");

        return value == 1;
    }

    private static object[] ReadArray(
        BinaryReader reader,
        int depth)
    {
        if (depth >= MaxMetadataDepth)
            throw new InvalidDataException(
                "Metadata nesting limit exceeded.");

        var elementType =
            (GgufValueType)reader.ReadUInt32();

        // The array header supplies element type and item count before its data.
        // GGUF arrays cannot contain arrays.
        if (elementType == GgufValueType.Array)
            throw new InvalidDataException(
                "Nested GGUF arrays are not supported.");

        ulong count = reader.ReadUInt64();

        if (count > MaxArrayItems)
            throw new InvalidDataException(
                $"Metadata array too large: {count}");

        var result = new object[(int)count];

        for (int i = 0; i < result.Length; i++)
        {
            result[i] = ReadValue(
                reader, elementType, depth + 1);
        }

        return result;
    }
}