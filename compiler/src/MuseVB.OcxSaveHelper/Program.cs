using System.ComponentModel;
using MuseVB.Compiler.ActiveX;
using MuseVB.WinForms;

namespace MuseVB.OcxSaveHelper;

// MuseVB.OcxSaveHelper — isolated OCX Save (2026-12-16).
//
//   MuseVB.OcxSaveHelper --request <request.json> --out <blob.bin>
//
// The request (OcxSaveHelperProtocol) carries the CLSID plus the
// state the designer captured from the live control: stored .frx
// blob, vendor save-to-file blob, property-bag blob, .frm scalars.
// This process hosts a FRESH instance through the same VbAxHost /
// AxHost container the designer uses, applies the state in VB6
// order (persisted blob depersisted before creation, then vendor
// Read, bag entries, scalars), and calls SaveOcxBlob — the exact
// IPersistStream Save that faults uncatchably in the IDE for
// F1Book. Here the fault kills only this helper; the IDE reports
// it, blocklists the CLSID, and keeps its vendor/bag capture.
//
// Exit 0 with one JSON result line on stdout
// ({"ok":true,"bytes":n} / {"ok":false,"error":...}); a native
// fault produces no result line, which is how the client tells a
// crash from a clean Save refusal.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? requestPath = null;
        string? outPath = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--request") requestPath = args[i + 1];
            else if (args[i] == "--out") outPath = args[i + 1];
        }
        if (requestPath is null || outPath is null)
        {
            Console.Out.WriteLine(OcxSaveHelperProtocol
                .SerializeResult(false,
                    "usage: MuseVB.OcxSaveHelper --request " +
                    "<request.json> --out <blob.bin>", 0));
            return 2;
        }

        try
        {
            if (!OcxSaveHelperProtocol.TryParseRequest(
                    File.ReadAllText(requestPath),
                    out var request, out var parseError) ||
                request is null)
            {
                Console.Out.WriteLine(OcxSaveHelperProtocol
                    .SerializeResult(false, parseError, 0));
                return 0;
            }
            var blob = SaveInIsolation(request);
            if (blob is null || blob.Length == 0)
            {
                Console.Out.WriteLine(OcxSaveHelperProtocol
                    .SerializeResult(false,
                        "control produced no persisted state " +
                        "(no IPersistStream/Storage/File)", 0));
                return 0;
            }
            File.WriteAllBytes(outPath, blob);
            Console.Out.WriteLine(OcxSaveHelperProtocol
                .SerializeResult(true, null, blob.Length));
            return 0;
        }
        catch (Exception ex)
            when (ex is not OutOfMemoryException)
        {
            // Clean failure envelope. A native fault inside the
            // control's Save never reaches here — the process
            // dies, and the missing result line is the signal.
            try
            {
                Console.Out.WriteLine(OcxSaveHelperProtocol
                    .SerializeResult(false,
                        ex.GetType().Name + ": " +
                        ex.Message.Split('\n')[0], 0));
            }
            catch { /* stdout gone; exit code still signals */ }
            return 0;
        }
    }

    private static byte[]? SaveInIsolation(OcxSaveRequest request)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // Offscreen sited host: AxHost needs a real parent window
        // for in-place activation, exactly as in the designer.
        using var form = new Form
        {
            Text = "MuseVB OCX Save helper",
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(-32000, -32000),
            Size = new System.Drawing.Size(800, 600),
        };
        var host = new VbAxHost(request.Clsid, request.TypeName,
            null, request.OcxFilePath, request.BitnessBits)
        {
            Name = request.ControlName.Length > 0
                ? request.ControlName : "OcxSaveHelperHost",
            Dock = DockStyle.Fill,
        };
        host.OcxDiagnostic += line =>
            Console.Error.WriteLine(line);
        ((ISupportInitialize)host).BeginInit();
        // Design-time ambient, like the designer: the control must
        // persist its design state, not run as a live app.
        host.AmbientDisplayName = host.Name;
        host.AmbientUserMode = false;

        // Persisted state first (VB6 order): a stream/storage blob
        // handed over before creation depersists via AxHost
        // OcxState instead of InitNew. A stored MuseVB bag is
        // applied as bag entries after creation instead.
        byte[]? storedBag = null;
        if (request.StoredBlob is { Length: > 0 } stored)
        {
            if (FrxPropertyBag.TryParse(stored) is not null)
                storedBag = stored;
            else
                host.LoadOcxBlob(stored);
        }

        form.Controls.Add(host);
        form.Show();
        ((ISupportInitialize)host).EndInit();
        host.EnsureOcx();
        Application.DoEvents();

        // Vendor document state next: the control's own load
        // method (F1Book Read / fpSpread LoadFromFile) restores
        // the cell/sheet state the bag cannot carry.
        if (request.VendorBlob is { Length: > 0 } vendor)
            host.LoadOcxBlob(vendor);
        if (storedBag is not null)
            ApplyBag(host, storedBag);
        if (request.BagBlob is { Length: > 0 } bag)
            ApplyBag(host, bag);

        // .frm scalars last, as in VB6/designer apply order.
        // Per-scalar isolation: one un-appliable value must not
        // lose the whole Save.
        foreach (var scalar in request.Scalars)
        {
            try
            {
                object? value = scalar.Kind switch
                {
                    "number" => scalar.Number,
                    "bool" => scalar.Bool,
                    _ => scalar.Text ?? "",
                };
                if (scalar.DispId != 0)
                    host.SetOcxProperty(scalar.Name,
                        scalar.DispId, value);
                else
                    host.TrySetMember(scalar.Name, value);
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine(
                    $"scalar {scalar.Name} not applied: " +
                    ex.Message.Split('\n')[0]);
            }
        }
        Application.DoEvents();

        // THE call this process exists for. If the control faults
        // here, this helper dies and the IDE survives.
        OcxBreadcrumb.Mark(
            $"ocx-save-helper SaveOcxBlob control={request.Clsid}");
        var blob = host.SaveOcxBlob();
        OcxBreadcrumb.Mark(
            $"ocx-save-helper SaveOcxBlob done control=" +
            $"{request.Clsid} bytes={blob?.Length ?? 0}");
        form.Close();
        return blob;
    }

    private static void ApplyBag(VbAxHost host, byte[] bagBytes)
    {
        if (FrxPropertyBag.TryParse(bagBytes) is not { } bag)
            return;
        foreach (var (name, value) in bag.Entries)
        {
            try
            {
                if (value.Value is string or bool or IConvertible)
                    host.TrySetMember(name, value.Value,
                        (int)value.Kind);
                else if (value.Kind == AxVarType.Dispatch &&
                         value.Value is byte[] blockBytes &&
                         FrxPropertyBag.TryParse(blockBytes)
                             is { } nested)
                    foreach (var (nestedName, nestedValue)
                             in nested.Entries)
                        if (nestedValue.Value is string or bool
                            or IConvertible)
                            host.ApplyOcxNestedBagValue(name,
                                nestedName, nestedValue.Value);
                else if (value.Value is byte[] image)
                    // Picture object converted to bytes at bag
                    // capture; no-op when the property is not a
                    // picture.
                    host.SetOcxPicture(name, image);
            }
            catch (Exception ex)
                when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine(
                    $"bag entry {name} not applied: " +
                    ex.Message.Split('\n')[0]);
            }
        }
    }
}
