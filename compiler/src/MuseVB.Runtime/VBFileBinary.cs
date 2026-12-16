using System.Reflection;
using System.Text;

namespace MuseVB;

/// <summary>
/// Binary / Random file access: Put / Get / Seek / Loc / LOF.
/// Serialization follows VB6 storage sizes (Integer 2, Long 4,
/// Single 4, Double 8, Currency 8 scaled by 10000, Boolean 2,
/// Date 8 as OLE double, Byte 1). Strings are written as raw bytes
/// (UTF-8; VB6 ANSI/CP949 is not reproduced — a file written and
/// read back by MuseVB round-trips, a VB6-written Korean file may not).
/// UDTs serialize field by field; String * n fields use their fixed
/// width, variable strings in a UDT are length-prefixed (2 bytes)
/// in Binary mode as in VB6.
/// </summary>
public static partial class VBFile
{
    private static OpenFile GetRaw(object? fileNumber)
    {
        var f = Get(VB.CLng(fileNumber), forInput: true);
        if (f.Raw is null) throw new VBRuntimeException(54);
        return f;
    }

    private static OpenFile GetAny(object? fileNumber)
    {
        var n = VB.CLng(fileNumber);
        if (!Files.TryGetValue(n, out var f)) throw new VBRuntimeException(52);
        return f;
    }

    public static int Lof(object? fileNumber)
    {
        var f = GetAny(fileNumber);
        if (f.Raw is not null) return checked((int)f.Raw.Length);
        // Sequential: VB6 LOF is the file length in bytes.
        f.Writer?.Flush();
        var stream = (f.Reader?.BaseStream ?? f.Writer?.BaseStream)
            ?? throw new VBRuntimeException(52);
        return checked((int)stream.Length);
    }

    /// <summary>Loc: Random = last record number, Binary = byte
    /// position, sequential = position / 128 (VB6 approximation).</summary>
    public static int Loc(object? fileNumber)
    {
        var f = GetAny(fileNumber);
        if (f.Raw is null) return 0;
        return f.FileMode == Mode.Random
            ? (int)(f.Raw.Position / Math.Max(1, f.RecordLength))
            : checked((int)f.Raw.Position);
    }

    public static int Seek(object? fileNumber)
    {
        var raw = GetAny(fileNumber);
        if (raw.Raw is null)
        {
            raw.Writer?.Flush();
            var stream = raw.Reader?.BaseStream ?? raw.Writer?.BaseStream;
            return stream is null ? 1 : checked((int)stream.Position) + 1;
        }
        var f = raw;
        return f.FileMode == Mode.Random
            ? (int)(f.Raw!.Position / Math.Max(1, f.RecordLength)) + 1
            : checked((int)f.Raw!.Position) + 1;
    }

    public static void SeekTo(object? fileNumber, object? position)
    {
        var f = GetRaw(fileNumber);
        var pos = VB.CLng(position);
        if (pos < 1) throw new VBRuntimeException(63);
        f.Raw!.Position = f.FileMode == Mode.Random
            ? (long)(pos - 1) * f.RecordLength
            : pos - 1;
    }

    private static void PositionForRecord(OpenFile f, object? record)
    {
        if (record is null) return;
        var rec = VB.CLng(record);
        if (rec < 1) throw new VBRuntimeException(63);
        f.Raw!.Position = f.FileMode == Mode.Random
            ? (long)(rec - 1) * f.RecordLength
            : rec - 1;
    }

    /// <summary>Put #n, [record,] value. In Random mode the value is
    /// padded/truncated to the record length.</summary>
    public static void Put(object? fileNumber, object? record, object? value)
    {
        var f = GetRaw(fileNumber);
        PositionForRecord(f, record);
        var bytes = SerializeValue(value);
        if (f.FileMode == Mode.Random)
        {
            var padded = new byte[f.RecordLength];
            if (value is string)
                Array.Fill(padded, (byte)' ');
            Array.Copy(bytes, padded, Math.Min(bytes.Length, padded.Length));
            bytes = padded;
        }
        f.Raw!.Write(bytes, 0, bytes.Length);
        f.Raw.Flush();
    }

    /// <summary>Get #n, [record,] var: read into a value of the
    /// target's type. fixedLength > 0 for String * n targets;
    /// for a plain String target in Binary mode VB6 reads
    /// Len(var) bytes, so the caller passes the current length.</summary>
    public static object? GetValue(object? fileNumber, object? record,
        Type targetType, int fixedLength, int currentLength = 0)
    {
        var f = GetRaw(fileNumber);
        PositionForRecord(f, record);
        var size = fixedLength > 0 ? fixedLength
            : f.FileMode == Mode.Random ? f.RecordLength
            : targetType == typeof(string) ? currentLength
            : StorageSize(targetType, null);
        if (size < 0) size = f.RecordLength;
        var bytes = new byte[size];
        var read = f.Raw!.Read(bytes, 0, size);
        if (read == 0 && f.FileMode == Mode.Random)
            throw new VBRuntimeException(63);
        if (targetType == typeof(string))
            return Encoding.UTF8.GetString(bytes, 0, read);
        return DeserializeValue(bytes, targetType);
    }

    /// <summary>Storage size, or -1 when variable (UDT with a
    /// variable-length string / plain string without a width).</summary>
    public static int StorageSize(Type type, object? value)
    {
        if (type == typeof(byte)) return 1;
        if (type == typeof(short) || type == typeof(bool)) return 2;
        if (type == typeof(int) || type == typeof(float)) return 4;
        if (type == typeof(double) || type == typeof(decimal) ||
            type == typeof(DateTime) || type == typeof(long)) return 8;
        if (type == typeof(string))
            return value is string s ? Encoding.UTF8.GetByteCount(s) : -1;
        if (type.IsValueType)
        {
            var total = 0;
            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                var fixedLen = field.GetCustomAttribute<VBFixedStringAttribute>()?.Length;
                if (fixedLen is not null) { total += fixedLen.Value; continue; }
                var size = StorageSize(field.FieldType,
                    value is null ? null : field.GetValue(value));
                if (size < 0) return -1;
                total += size;
            }
            return total;
        }
        return -1;
    }

    public static byte[] SerializeValue(object? value)
    {
        using var stream = new MemoryStream();
        WriteValue(stream, value, value?.GetType() ?? typeof(object), null);
        return stream.ToArray();
    }

    private static void WriteValue(Stream stream, object? value, Type type,
        int? fixedLength)
    {
        switch (value)
        {
            case null: return;
            case byte b: stream.WriteByte(b); return;
            case short s: stream.Write(BitConverter.GetBytes(s)); return;
            case bool bo:
                stream.Write(BitConverter.GetBytes((short)(bo ? -1 : 0))); return;
            case int i: stream.Write(BitConverter.GetBytes(i)); return;
            case long l: stream.Write(BitConverter.GetBytes(l)); return;
            case float f: stream.Write(BitConverter.GetBytes(f)); return;
            case double d: stream.Write(BitConverter.GetBytes(d)); return;
            case decimal m:
                stream.Write(BitConverter.GetBytes(
                    (long)Math.Round(m * 10000m))); return;
            case DateTime dt:
                stream.Write(BitConverter.GetBytes(
                    (dt - VB.ZeroDate).TotalDays)); return;
            case string str:
            {
                var bytes = Encoding.UTF8.GetBytes(str);
                if (fixedLength is not null)
                {
                    var padded = new byte[fixedLength.Value];
                    Array.Copy(bytes, padded,
                        Math.Min(bytes.Length, padded.Length));
                    // VB6 pads fixed strings with spaces on disk.
                    for (var i = bytes.Length; i < padded.Length; i++)
                        padded[i] = (byte)' ';
                    stream.Write(padded);
                }
                else stream.Write(bytes);
                return;
            }
            case Enum e:
                stream.Write(BitConverter.GetBytes(Convert.ToInt32(e))); return;
            default:
            {
                if (!type.IsValueType) throw new VBRuntimeException(13);
                foreach (var field in type.GetFields(
                             BindingFlags.Public | BindingFlags.Instance))
                {
                    var fixedLen = field
                        .GetCustomAttribute<VBFixedStringAttribute>()?.Length;
                    WriteValue(stream, field.GetValue(value),
                        field.FieldType, fixedLen);
                }
                return;
            }
        }
    }

    public static object DeserializeValue(byte[] bytes, Type type)
    {
        using var stream = new MemoryStream(bytes);
        return ReadValue(stream, type, null) ?? Activator.CreateInstance(type)!;
    }

    private static object? ReadValue(Stream stream, Type type, int? fixedLength)
    {
        byte[] Read(int count)
        {
            var buffer = new byte[count];
            var read = stream.Read(buffer, 0, count);
            return buffer;
        }
        if (type == typeof(byte)) return Read(1)[0];
        if (type == typeof(short)) return BitConverter.ToInt16(Read(2));
        if (type == typeof(bool)) return BitConverter.ToInt16(Read(2)) != 0;
        if (type == typeof(int)) return BitConverter.ToInt32(Read(4));
        if (type == typeof(long)) return BitConverter.ToInt64(Read(8));
        if (type == typeof(float)) return BitConverter.ToSingle(Read(4));
        if (type == typeof(double)) return BitConverter.ToDouble(Read(8));
        if (type == typeof(decimal))
            return BitConverter.ToInt64(Read(8)) / 10000m;
        if (type == typeof(DateTime))
            return VB.ZeroDate.AddDays(BitConverter.ToDouble(Read(8)));
        if (type == typeof(string))
        {
            var count = fixedLength ?? (int)(stream.Length - stream.Position);
            return Encoding.UTF8.GetString(Read(count));
        }
        if (type.IsEnum) return Enum.ToObject(type, BitConverter.ToInt32(Read(4)));
        if (type.IsValueType)
        {
            var boxed = Activator.CreateInstance(type)!;
            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                var fixedLen = field
                    .GetCustomAttribute<VBFixedStringAttribute>()?.Length;
                field.SetValue(boxed,
                    ReadValue(stream, field.FieldType, fixedLen));
            }
            return boxed;
        }
        throw new VBRuntimeException(13);
    }
}
