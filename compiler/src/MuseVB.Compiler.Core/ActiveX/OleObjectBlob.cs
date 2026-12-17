namespace MuseVB.Compiler.ActiveX;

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
// MuseVB-written blobs are the raw persist stream with no prefix.
//
// Candidates therefore try, in order:
//   1. prefix-stripped payload when the DWORD exactly accounts
//      for the slice (genuine VB6 entry),
//   2. the slice as-is (MuseVB-written raw stream),
//   3. DWORD-sized payload when trailing bytes follow (slice ran
//      to EOF past unreferenced data).
// LoadOcxBlob tries each on a fresh stream; first success wins.
// ---------------------------------------------------------------------

#if MuseVB_LINKED_INTERNAL
internal
#else
public
#endif
static class OleObjectBlob
{
    // MuseVB-tagged persisted state for the persistence interfaces
    // whose bytes are not self-identifying. IPersistStorage
    // produces an OLE compound file (magic below, stored raw so
    // a genuine VB6 storage blob is recognised too) and
    // IPersistStreamInit/IPersistStream produce the raw stream
    // VB6 stored; IPersistFile produces an arbitrary vendor file
    // (F1Book workbook, fpSpread sheet file, ...), so MuseVB wraps
    // it: "MuseVBOCX1" + kind byte 'F' + payload. LoadOcxBlob
    // unwraps before handing the payload to IPersistFile::Load.
    private static readonly byte[] TagMagic =
        "MuseVBOCX1"u8.ToArray();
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
    /// is not MuseVB-tagged file state.</summary>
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

    // ---- vendor save-to-file state (2026-12-15) -------------------
    // F1Book's in-process IPersistStream Save faults with
    // ExecutionEngineException in every form (stream, raw
    // OleSaveToStream, AxHost OcxState getter) and its property
    // bag does not carry cell data, so internal-edit changes
    // were lost on save/close/reopen. Sheet controls expose
    // their own document persistence as dispatch methods
    // (F1Book Write/Read, fpSpread SaveToFile/LoadFromFile);
    // VendorStateDiscovery finds such a pair in the type
    // library, the designer captures through it to a temp
    // file, and the bytes ride in the .frx OleObjectBlob
    // tagged 'V' with the method names + load argument
    // attempts, so restore (designer reopen AND generated
    // runtime code, both via VbAxHost.LoadOcxBlob) needs no
    // type-library model.

    /// <summary>Wrap vendor save-to-file bytes + restore
    /// recipe for .frx storage.</summary>
    public static byte[] WrapVendorState(VendorStateBlob state)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(TagMagic);
            writer.Write((byte)'V');
            writer.Write(state.SaveMethod);
            writer.Write(state.LoadMethod);
            writer.Write(state.FileName);
            writer.Write(state.LoadAttempts.Count);
            foreach (var attempt in state.LoadAttempts)
            {
                writer.Write(attempt.Count);
                foreach (var arg in attempt)
                {
                    writer.Write(arg.Kind);
                    writer.Write(arg.IntValue);
                    writer.Write(arg.BoolValue);
                    writer.Write(arg.TextValue ?? "");
                    writer.Write(arg.RealValue);
                    // ByRef rides in the VtHint field as
                    // VT_BYREF (0x4000), the dispatch-hint
                    // convention: blobs written before ByRef
                    // scalars were allowed (2026-12-16) have
                    // the flag clear and read back unchanged.
                    writer.Write(arg.DispatchHint);
                }
            }
            writer.Write(state.Payload.Length);
            writer.Write(state.Payload);
            // Trailing load DispId (2026-12-16 audit):
            // restore must invoke the exact load overload
            // discovery picked, not the name's default
            // overload. Trailing so both directions stay
            // readable: an older IDE reads the payload by
            // its length prefix and ignores the extra
            // bytes; this reader treats a missing tail
            // (older blob) as DispId 0 = call by name.
            writer.Write(state.LoadDispId);
        }
        return stream.ToArray();
    }

    /// <summary>Unwrap vendor save-to-file state; null when
    /// the blob is not MuseVB-tagged vendor state (or is
    /// truncated/corrupt — never throws).</summary>
    public static VendorStateBlob? UnwrapVendorState(byte[] slice)
    {
        foreach (var candidate in Candidates(slice))
        {
            if (candidate.Length <= TagMagic.Length + 1 ||
                !candidate.AsSpan(0, TagMagic.Length)
                    .SequenceEqual(TagMagic) ||
                candidate[TagMagic.Length] != (byte)'V')
                continue;
            try
            {
                using var stream = new MemoryStream(candidate,
                    TagMagic.Length + 1,
                    candidate.Length - TagMagic.Length - 1);
                using var reader = new BinaryReader(stream);
                var save = reader.ReadString();
                var load = reader.ReadString();
                var fileName = reader.ReadString();
                var attemptCount = reader.ReadInt32();
                // Discovery always stores at least one load
                // attempt with at least the filename arg;
                // zero/oversized counts are corrupt, not a
                // recipe restore could call.
                if (attemptCount is < 1 or > 64) return null;
                var attempts =
                    new List<IReadOnlyList<VendorArg>>();
                for (var i = 0; i < attemptCount; i++)
                {
                    var argCount = reader.ReadInt32();
                    if (argCount is < 1 or > 32) return null;
                    var args = new List<VendorArg>();
                    for (var j = 0; j < argCount; j++)
                    {
                        var kind = reader.ReadInt32();
                        var intValue = reader.ReadInt64();
                        var boolValue = reader.ReadBoolean();
                        var textValue = reader.ReadString();
                        var realValue = reader.ReadDouble();
                        var hint = reader.ReadInt32();
                        if (kind is < VendorArg.FilePathKind
                                or > VendorArg.MissingKind)
                            return null;
                        args.Add(new VendorArg(
                            kind, intValue, boolValue,
                            textValue, realValue,
                            hint & ~0x4000,
                            ByRef: (hint & 0x4000) != 0));
                    }
                    attempts.Add(args);
                }
                var payloadLength = reader.ReadInt32();
                if (payloadLength < 0 ||
                    payloadLength > stream.Length - stream.Position)
                    return null;
                var payload = reader.ReadBytes(payloadLength);
                if (payload.Length != payloadLength) return null;
                // Optional trailing load DispId (see
                // WrapVendorState); absent in older blobs.
                var loadDispId =
                    stream.Length - stream.Position >= 4
                        ? reader.ReadInt32() : 0;
                return new VendorStateBlob(save, load, fileName,
                    attempts, payload, loadDispId);
            }
            catch (Exception ex)
                when (ex is IOException or FormatException
                          or ArgumentException)
            {
                return null;
            }
        }
        return null;
    }

    // ---- sheet-cell dispatch state (2026-12-16) ------------------
    // F1Book: vendor Write/Read rejected (no exact-token
    // FileType constant), IPersistPropertyBag QI missed on
    // a wrong IID (fixed 2026-12-17), isolated
    // Save helper gated off (incomplete input) — cell edits
    // reset on save/close/reopen. Cells are readable/writable
    // by dispatch (EntryRC & friends), so the designer
    // captures non-empty cells and stores them tagged 'C';
    // LoadOcxBlob replays them. See SheetCellBlob.

    /// <summary>Wrap sheet-cell state for .frx storage.</summary>
    public static byte[] WrapSheetCells(SheetCellBlob state)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(TagMagic);
            writer.Write((byte)'C');
            writer.Write(state.NumSheets);
            writer.Write(state.ActiveSheet);
            writer.Write(state.SheetNames.Count);
            foreach (var name in state.SheetNames)
                writer.Write(name ?? "");
            writer.Write(state.Entries.Count);
            foreach (var entry in state.Entries)
            {
                writer.Write(entry.Sheet);
                writer.Write(entry.Row);
                writer.Write(entry.Col);
                writer.Write(entry.Kind);
                writer.Write(entry.TextValue ?? "");
                writer.Write(entry.RealValue);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Unwrap sheet-cell state; null when the blob
    /// is not MuseVB-tagged cell state (or is
    /// truncated/corrupt — never throws).</summary>
    public static SheetCellBlob? UnwrapSheetCells(byte[] slice)
    {
        foreach (var candidate in Candidates(slice))
        {
            if (candidate.Length <= TagMagic.Length + 1 ||
                !candidate.AsSpan(0, TagMagic.Length)
                    .SequenceEqual(TagMagic) ||
                candidate[TagMagic.Length] != (byte)'C')
                continue;
            try
            {
                using var stream = new MemoryStream(candidate,
                    TagMagic.Length + 1,
                    candidate.Length - TagMagic.Length - 1);
                using var reader = new BinaryReader(stream);
                var numSheets = reader.ReadInt32();
                var activeSheet = reader.ReadInt32();
                var nameCount = reader.ReadInt32();
                if (numSheets is < 1 or > 256 ||
                    activeSheet is < 1 or > 256 ||
                    nameCount is < 0 or > 256) return null;
                var names = new List<string>();
                for (var i = 0; i < nameCount; i++)
                    names.Add(reader.ReadString());
                var entryCount = reader.ReadInt32();
                if (entryCount is < 0 or > 1_000_000)
                    return null;
                var entries = new List<SheetCellEntry>();
                for (var i = 0; i < entryCount; i++)
                {
                    var sheet = reader.ReadInt32();
                    var row = reader.ReadInt32();
                    var col = reader.ReadInt32();
                    var kind = reader.ReadInt32();
                    var text = reader.ReadString();
                    var real = reader.ReadDouble();
                    if (sheet is < 1 or > 256 ||
                        row is < 1 or > 1_000_000 ||
                        col is < 1 or > 16_384 ||
                        kind is < SheetCellEntry.EntryKind
                            or > SheetCellEntry.NumberKind)
                        return null;
                    entries.Add(new SheetCellEntry(
                        sheet, row, col, kind, text, real));
                }
                return new SheetCellBlob(numSheets,
                    activeSheet, names, entries);
            }
            catch (Exception ex)
                when (ex is IOException or FormatException
                          or ArgumentException)
            {
                return null;
            }
        }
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
