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
