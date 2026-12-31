using System.Buffers.Binary;

if (args.Length != 2)
{
    Console.Error.WriteLine(
        "Usage: f32reader <model.gguf> <tensor-name>");
    return 1;
}

try
{
    var model = GgufReader.Read(args[0]);
    var tensor = model.Tensors.FirstOrDefault(
        candidate => candidate.Name == args[1]);

    if (tensor is null)
        throw new InvalidDataException(
            $"Tensor not found: {args[1]}");

    using var stream = File.OpenRead(args[0]);
    float[] values = F32Reader.ReadF32(stream, tensor);

    Console.WriteLine($"Tensor: {tensor.Name}");
    Console.WriteLine($"Dimensions: [{string.Join(", ", tensor.Dimensions)}]");
    Console.WriteLine($"Elements: {values.Length}");

    for (int i = 0; i < Math.Min(8, values.Length); i++)
        Console.WriteLine($"[{i}] = {values[i]:G9}");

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

public static class F32Reader
{
    private const uint GgmlTypeF32 = 0;

    public static float[] ReadF32(
        Stream stream,
        GgufTensor tensor)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(tensor);

        if (!stream.CanRead || !stream.CanSeek)
            throw new NotSupportedException(
                "A readable, seekable stream is required.");

        if (tensor.Type != GgmlTypeF32)
            throw new NotSupportedException(
                $"Tensor {tensor.Name} is not F32.");

        if (tensor.Dimensions.Length == 0)
            throw new InvalidDataException(
                "Tensor has no dimensions.");

        long elementCount = 1;

        foreach (ulong dimension in tensor.Dimensions)
        {
            if (dimension == 0 || dimension > long.MaxValue)
                throw new InvalidDataException(
                    "Invalid tensor dimension.");

            elementCount = checked(
                elementCount * (long)dimension);
        }

        long byteCount = checked(
            elementCount * sizeof(float));

        if (tensor.AbsoluteOffset < 0 ||
            tensor.AbsoluteOffset > stream.Length ||
            byteCount > stream.Length - tensor.AbsoluteOffset)
        {
            throw new InvalidDataException(
                $"Tensor {tensor.Name} exceeds file bounds.");
        }

        if (byteCount > int.MaxValue ||
            elementCount > int.MaxValue)
        {
            throw new NotSupportedException(
                "Tensor is too large for this reader.");
        }

        int count = checked((int)elementCount);
        int bytesRequired = checked((int)byteCount);

        stream.Position = tensor.AbsoluteOffset;

        byte[] bytes = new byte[bytesRequired];
        stream.ReadExactly(bytes);

        var values = new float[count];

        for (int i = 0; i < count; i++)
        {
            int offset = i * sizeof(float);
            int bits = BinaryPrimitives.ReadInt32LittleEndian(
                bytes.AsSpan(offset, sizeof(float)));
            values[i] = BitConverter.Int32BitsToSingle(bits);
        }

        return values;
    }
}