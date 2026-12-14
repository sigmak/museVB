namespace VB7.Compiler.ActiveX;

// ---------------------------------------------------------------------
// .frx OleObjectBlob payload candidates (2026-12-14 acceptance:
// F1Book sheet with an Excel form loaded at design time must show
// exactly as-is when the VB6 project opens in the 32-bit IDE).
//
// A genuine VB6 .frx entry is length-prefixed: the first DWORD is
// the entry size (payload length, or payload + the 4 header bytes
// — both forms appear across VB6 property kinds; pictures use the
// 12-byte variant with the 'lt' marker). The control's
// IPersistStreamInit::Load expects only the payload after that
// prefix; feeding it the whole slice makes strict controls
// (F1Book) reject or ignore the state and show a blank sheet.
// VB7-written blobs are the raw persist stream with no prefix.
//
// Candidates therefore try, in order:
//   1. prefix-stripped payload when the DWORD exactly accounts
//      for the slice (genuine VB6 entry),
//   2. the slice as-is (VB7-written raw stream),
//   3. DWORD-sized payload when trailing bytes follow (slice ran
//      to EOF past unreferenced data).
// LoadOcxBlob tries each on a fresh stream; first success wins.
// ---------------------------------------------------------------------

#if VB7_LINKED_INTERNAL
internal
#else
public
#endif
static class OleObjectBlob
{
    // VB7-tagged persisted state for the persistence interfaces
    // whose bytes are not self-identifying. IPersistStorage
    // produces an OLE compound file (magic below, stored raw so
    // a genuine VB6 storage blob is recognised too) and
    // IPersistStreamInit/IPersistStream produce the raw stream
    // VB6 stored; IPersistFile produces an arbitrary vendor file
    // (F1Book workbook, fpSpread sheet file, ...), so VB7 wraps
    // it: "VB7OCX1" + kind byte 'F' + payload. LoadOcxBlob
    // unwraps before handing the payload to IPersistFile::Load.
    private static readonly byte[] TagMagic =
        "VB7OCX1"u8.ToArray();
    private static readonly byte[] CompoundMagic =
        { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    /// <summary>True when the payload is an OLE compound file
    /// (IPersistStorage state), allowing for the VB6 .frx
    /// length prefix in front of it.</summary>
    public static bool IsCompoundFile(byte[] slice) =>
        Candidates(slice).Any(candidate =>
            candidate.Length >= CompoundMagic.Length &&
            candidate.AsSpan(0, CompoundMagic.Length)
                .SequenceEqual(CompoundMagic));

    /// <summary>The compound-file payload (length prefix
    /// stripped), or null when this is not storage state.</summary>
    public static byte[]? CompoundPayload(byte[] slice) =>
        Candidates(slice).FirstOrDefault(candidate =>
            candidate.Length >= CompoundMagic.Length &&
            candidate.AsSpan(0, CompoundMagic.Length)
                .SequenceEqual(CompoundMagic));

    /// <summary>Wrap IPersistFile bytes for .frx storage.</summary>
    public static byte[] WrapFileState(byte[] payload)
    {
        var result = new byte[TagMagic.Length + 1 + payload.Length];
        TagMagic.CopyTo(result, 0);
        result[TagMagic.Length] = (byte)'F';
        payload.CopyTo(result, TagMagic.Length + 1);
        return result;
    }

    /// <summary>Unwrap IPersistFile bytes; null when the blob
    /// is not VB7-tagged file state.</summary>
    public static byte[]? UnwrapFileState(byte[] slice)
    {
        foreach (var candidate in Candidates(slice))
            if (candidate.Length > TagMagic.Length + 1 &&
                candidate.AsSpan(0, TagMagic.Length)
                    .SequenceEqual(TagMagic) &&
                candidate[TagMagic.Length] == (byte)'F')
                return candidate[(TagMagic.Length + 1)..];
        return null;
    }

    /// <summary>Short content fingerprint for Output-log
    /// comparison of entry/exit/stored blobs (FNV-1a; identity
    /// check only, not security).</summary>
    public static string Fingerprint(byte[]? bytes)
    {
        if (bytes is null) return "none";
        var hash = 14695981039346656037UL;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return $"{bytes.Length} bytes #{hash:x16}";
    }

    public static IReadOnlyList<byte[]> Candidates(byte[] slice)
    {
        var result = new List<byte[]>();
        void Add(byte[] candidate)
        {
            if (candidate.Length > 0 &&
                !result.Any(existing =>
                    existing.AsSpan().SequenceEqual(candidate)))
                result.Add(candidate);
        }

        if (slice.Length > 4)
        {
            var declared = BitConverter.ToUInt32(slice, 0);
            if (declared == slice.Length - 4 ||
                declared == slice.Length)
                Add(slice[4..]);
            Add(slice);
            if (declared > 0 && declared < slice.Length - 4)
                Add(slice[4..(4 + (int)declared)]);
        }
        else
        {
            Add(slice);
        }
        return result;
    }
}
