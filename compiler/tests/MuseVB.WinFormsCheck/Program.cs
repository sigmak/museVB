using MuseVB.Compiler;
using MuseVB.Compiler.ActiveX;

// Roadmap phase 3A acceptance check (headless; WinForms cannot run
// on Linux, so this verifies compile + generated code + .frm model):
//  1. .frm parse -> serialize -> re-parse round-trip on every sample
//     .frm plus a synthetic designer section (menus, nesting, control
//     arrays, BeginProperty Font, &H colors, doubled quotes, .frx).
//  2. Samples 01/03/04/08/10 compile to WinForms exe payloads;
//     generated C# contains event wiring + twips conversion.
//  3. A synthetic form using every mapped control compiles.
//  4. apphost patching embeds the dll name + GUI subsystem.
//  5. Real ActiveX hosting (2026-12-13): fixture type-library model
//     -> generated Ax<Name> wrapper compiles against MuseVB.WinForms,
//     typed property/method/event wiring, .frx property bag +
//     OleObjectBlob, PE bitness + win-x86/win-x64 decision.
// Exit code = number of failures.

var examplesDir = args.Length > 0
    ? Path.GetFullPath(args[0])
    : FindExamplesDir();

static string FindExamplesDir()
{
    // Fresh-clone layout: samples are examples/ at the repo root,
    // one level above compiler/. Local workspace layout keeps them
    // under fork/examples/. Accept both (01-Calculator guards
    // against matching compiler/samples, which is something else).
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        foreach (var rel in new[] { "examples", Path.Combine("fork", "examples") })
        {
            var candidate = Path.Combine(dir.FullName, rel);
            if (Directory.Exists(Path.Combine(candidate, "01-Calculator")))
                return candidate;
        }
        dir = dir.Parent;
    }
    throw new DirectoryNotFoundException(
        "examples (with 01-Calculator) not found above " +
        AppContext.BaseDirectory);
}

var failures = 0;
var checks = 0;

void Check(string name, Action body)
{
    checks++;
    try
    {
        body();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
    }
}

static void Assert(bool condition, string what)
{
    if (!condition) throw new InvalidOperationException("assert failed: " + what);
}

// ---- 1. .frm round-trip ----------------------------------------------
var frmFiles = Directory.GetFiles(examplesDir, "*.frm",
    SearchOption.AllDirectories).OrderBy(f => f).ToList();
foreach (var frmFile in frmFiles)
{
    var label = Path.GetRelativePath(examplesDir, frmFile);
    Check($"frm-roundtrip {label}", () =>
    {
        var source = File.ReadAllText(frmFile).Replace("\r\n", "\n");
        var doc = FrmParser.Parse(source);
        var serialized = FrmSerializer.Serialize(doc);
        var reparsed = FrmParser.Parse(serialized);
        Assert(DeepEqual(doc.Root, reparsed.Root), "tree differs after round-trip");
        Assert(reparsed.Code == doc.Code, "code section differs");
        // Samples are written in VB6 layout, so serialization should
        // reproduce the designer section almost byte-for-byte.
        var designerEnd = source.IndexOf("\nOption", StringComparison.Ordinal);
        if (designerEnd > 0)
        {
            var originalDesigner = source[..(designerEnd + 1)];
            var serializedDesigner = serialized[..(serialized.IndexOf(
                "\nOption", StringComparison.Ordinal) + 1)];
            Assert(serializedDesigner == originalDesigner,
                "designer text differs:\n--- original ---\n" + originalDesigner +
                "--- serialized ---\n" + serializedDesigner);
        }
    });
}

Check("frm-roundtrip synthetic (menus/nesting/array/font/frx)", () =>
{
    var doc = FrmParser.Parse(SyntheticFrm);
    Assert(doc.ObjectReferences.Count == 1, "Object= ref kept");
    Assert(doc.Root.GetString("Caption") == "Synthetic \"quoted\" form",
        "doubled quotes decoded");
    Assert(doc.Root.GetInt("BackColor") == unchecked((int)0x80000005),
        "&H80000005& is signed OLE system color");
    var frame = doc.FindControl("fraOptions")!;
    Assert(frame.Children.Count == 2, "frame children nested");
    var menu = doc.FindControl("mnuFile")!;
    Assert(menu.Children.Count == 3 && menu.Children[1].Children.Count == 1,
        "nested submenus");
    var arrayButtons = doc.AllControls()
        .Where(c => c.Name == "cmdDigit").ToList();
    Assert(arrayButtons.Count == 3 && arrayButtons[2].Index == 2,
        "control array indices");
    var font = doc.FindControl("lblTitle")!.GetProperty("Font")!;
    Assert(font.IsBlock && font.GetSubString("Name") == "MS Sans Serif" &&
           font.GetSubNumber("Size") == 12, "BeginProperty Font");
    var picture = doc.FindControl("picCanvas")!.GetProperty("Picture")!.Value;
    Assert(picture is FrmValue.FrxReference { File: "Synthetic.frx" },
        ".frx reference");
    Assert(doc.FindControl("chkGray")!.GetProperty("Enabled")!.Comment == "True",
        "trailing comment kept");

    var serialized = FrmSerializer.Serialize(doc);
    var reparsed = FrmParser.Parse(serialized);
    Assert(DeepEqual(doc.Root, reparsed.Root), "synthetic tree round-trip");
    Assert(reparsed.Code == doc.Code, "synthetic code round-trip");
    Assert(FrmSerializer.Serialize(reparsed) == serialized,
        "serialization is a fixed point");

    // Designer-style edit: set a property, position preserved.
    var label = reparsed.FindControl("lblTitle")!;
    var before = label.Properties.Select(p => p.Name).ToList();
    label.SetProperty("Caption", new FrmValue.String("Edited"));
    label.SetProperty("ToolTipText", new FrmValue.String("hint"));
    Assert(label.GetString("Caption") == "Edited", "edited caption");
    Assert(label.Properties.Take(before.Count).Select(p => p.Name)
        .SequenceEqual(before), "property order preserved on edit");
    var edited = FrmParser.Parse(FrmSerializer.Serialize(reparsed));
    Assert(edited.FindControl("lblTitle")!.GetString("ToolTipText") == "hint",
        "new property survives round-trip");
});

static bool DeepEqual(FrmControl a, FrmControl b)
{
    if (a.TypeName != b.TypeName || a.Name != b.Name) return false;
    if (a.Properties.Count != b.Properties.Count) return false;
    for (var i = 0; i < a.Properties.Count; i++)
        if (!PropertyEqual(a.Properties[i], b.Properties[i])) return false;
    if (a.Children.Count != b.Children.Count) return false;
    return a.Children.Zip(b.Children).All(pair => DeepEqual(pair.First, pair.Second));
}

static bool PropertyEqual(FrmProperty a, FrmProperty b)
{
    if (a.Name != b.Name || a.Comment != b.Comment) return false;
    if (a.IsBlock != b.IsBlock) return false;
    if (a.IsBlock)
        return a.SubProperties!.Count == b.SubProperties!.Count &&
               a.SubProperties.Zip(b.SubProperties)
                   .All(pair => PropertyEqual(pair.First, pair.Second));
    return Equals(a.Value, b.Value);
}

// ---- 2. sample WinForms compiles --------------------------------------
(string Dir, string[] ExpectInCSharp)[] samples =
{
    ("01-Calculator", new[]
    {
        "cmdAdd.Click += (s, e) => cmdAdd_Click();",
        "this.Load += (s, e) => Form_Load();",
        "ClientSize = new System.Drawing.Size(267, 200); // 4000x3000 twips / 15",
        "txtDisplay.Left = 120; // twips",
        "Application.Run(Form1.Default)",
    }),
    ("03-TodoList", new[]
    {
        "lstTasks.AddItem(txtNew.Text);",
        "lstTasks.ListIndex",
        "MuseVB.WinForms.VbListBox lstTasks",
    }),
    ("04-Clock", new[]
    {
        "Timer1.Tick += (s, e) => Timer1_Timer();",
        "Timer1.Interval = 1000;",
        "lblTime.Caption",
    }),
    ("08-ArraySort", new[] { "cmdSort.Click +=", "lblResult.Caption" }),
    ("10-FormNavigation", new[]
    {
        "Form2.Default.Show();",
        "MuseVB.WinForms.VbForms.Unload(this);",
        "Application.Run(Form1.Default)",
    }),
    // Remaining samples compile too (10/10 WinForms).
    ("02-Notepad", new[] { "txtMain.MultiLine = true;" }),
    ("05-FileCopy", new[] { "Application.Run(Form1.Default)" }),
    ("06-JsonReader", new[] { "Application.Run(Form1.Default)" }),
    ("07-HttpGet", new[] { "txtResult.MultiLine = true;" }),
    ("09-ErrorHandling", new[] { "Application.Run(Form1.Default)" }),
};

foreach (var (dir, expect) in samples)
{
    Check($"winforms-compile {dir}", () =>
    {
        var (inputs, assemblyName, startup) = LoadSample(dir);
        var result = VbCompiler.CompileProject(inputs, assemblyName,
            new CompileOptions(WinForms: true, StartupForm: startup));
        Assert(result.IsWinForms && result.Dll.Length > 0, "dll produced");
        foreach (var text in expect)
            Assert(result.GeneratedCSharp.Contains(text),
                $"generated C# should contain: {text}");
        Console.WriteLine($"     {assemblyName}.dll {result.Dll.Length:N0} bytes");
    });
}

(List<ModuleInput>, string, string) LoadSample(string dirName)
{
    var dir = Path.Combine(examplesDir, dirName);
    var vbp = Directory.GetFiles(dir, "*.vbp").Single();
    var inputs = new List<ModuleInput>();
    var assemblyName = dirName;
    var startup = "Form1";
    foreach (var rawLine in File.ReadAllLines(vbp))
    {
        var eq = rawLine.IndexOf('=');
        if (eq < 0) continue;
        var key = rawLine[..eq].Trim().ToLowerInvariant();
        var value = rawLine[(eq + 1)..].Trim().Trim('"');
        switch (key)
        {
            case "name": assemblyName = value; break;
            case "startup": startup = value; break;
            case "form":
                inputs.Add(new ModuleInput(
                    File.ReadAllText(Path.Combine(dir, value)),
                    Path.GetFileNameWithoutExtension(value), ModuleKind.Form));
                break;
            case "module":
            case "class":
            {
                var parts = value.Split(';');
                inputs.Add(new ModuleInput(
                    File.ReadAllText(Path.Combine(dir, parts[1].Trim())),
                    parts[0].Trim(),
                    key == "class" ? ModuleKind.Class : ModuleKind.Standard));
                break;
            }
        }
    }
    return (inputs, assemblyName, startup);
}

// ---- 3. synthetic all-controls form -----------------------------------
Check("winforms-compile synthetic all-controls", () =>
{
    var inputs = new List<ModuleInput>
    {
        new(SyntheticFrm, "frmSynthetic", ModuleKind.Form),
    };
    var result = VbCompiler.CompileProject(inputs, "Synthetic",
        new CompileOptions(WinForms: true, StartupForm: "frmSynthetic"));
    var cs = result.GeneratedCSharp;
    foreach (var text in new[]
    {
        "MuseVB.WinForms.VbMenuItem mnuFile",
        "__menuStrip.Items.Add(mnuFile);",
        "mnuFile.DropDownItems.Add(mnuExit);",
        "fraOptions.Controls.Add(optTwo);", // reverse z-order add
        "cmdDigit = new MuseVB.WinForms.VbButton[3];",
        "cmdDigit[0].Click += (s, e) => cmdDigit_Click(0);",
        "cmdDigit[2].Click += (s, e) => cmdDigit_Click(2);",
        "chkGray.Value = 2;",
        "AcceptButton = cmdOk;",
        "MuseVB.WinForms.VbDialogs.MsgBox(",
        "MuseVB.WinForms.VbDialogs.InputBox(",
        "MuseVB.WinForms.VbForms.LoadPicture(",
        "MuseVB.VB.RGB(255, 0, 0)",
        "cboChoice.get_List(0)",
        "lstPick.set_Selected(MuseVB.VB.CLng(0), true);",
        "gridData.DataSource =",
        "this.FormClosing += (s, e) =>",
        "short __cancel = 0;",
        "txtName.KeyPress += (s, e) => {",
        "short __keyAscii = (short)(e.KeyChar);",
    })
        Assert(cs.Contains(text), $"generated C# should contain: {text}");
    Console.WriteLine($"     Synthetic.dll {result.Dll.Length:N0} bytes");
});

Check("winforms unknown VB type errors; external OCX is placeholder", () =>
{
    string Source(string type) => $"""
        VERSION 5.00
        Begin VB.Form Form1
           Caption = "X"
           Begin {type} wdg
              Height = 300
              Left = 120
              Top = 120
              Width = 2000
           End
        End
        Option Explicit
        """;
    // Unknown VB./MuseVB. type: still a clear compile error.
    try
    {
        VbCompiler.CompileProject(
            new[] { new ModuleInput(Source("VB.Widget"), "Form1",
                ModuleKind.Form) },
            "Bad", new CompileOptions(WinForms: true,
                StartupForm: "Form1"));
        throw new InvalidOperationException("expected CompileException");
    }
    catch (CompileException ex)
    {
        Assert(ex.Message.Contains("VB.Widget"), ex.Message);
    }
    // External dotted type (real VB6 OCX control): compiles to the
    // labeled placeholder (AxHost hosting not implemented yet).
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(Source("AcmeLib.Widget"), "Form1",
            ModuleKind.Form) },
        "OcxPlaceholder", new CompileOptions(WinForms: true,
            StartupForm: "Form1"));
    Assert(result.GeneratedCSharp.Contains("VbOcxPlaceholder wdg"),
        "external OCX type -> placeholder field");
    Assert(result.GeneratedCSharp.Contains(
               "OcxTypeName = \"AcmeLib.Widget\""),
        "placeholder carries the OCX type name");
});


// ---- 4b. Data toolbox components ---------------------------------------
// MuseVB.AdoConnection/AdoRecordset/AdoCommand tray components compile
// to the MuseVB.Ado.* runtime classes; design-time ActiveConnection /
// DataSource name references wire after all properties; ADO events
// pass through; MuseVB.DataGridView maps like VB.DataGrid.

const string DataToolboxFrm = """
    VERSION 5.00
    Begin VB.Form Form1
       Caption = "Data"
       ClientHeight = 6000
       ClientWidth = 9000
       Begin VB.TextBox txtConnection
          Height = 360
          Left = 120
          Text = "Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;Integrated Security=SSPI"
          Top = 120
          Width = 8000
       End
       Begin VB.CommandButton cmdOpen
          Caption = "Open"
          Height = 420
          Left = 120
          Top = 600
          Width = 1600
       End
       Begin VB.DataGrid DataGrid1
          AllowAddNew = -1
          AllowDelete = 0
          AllowUpdate = -1
          Caption = "authors"
          DataSource = "Recordset1"
          Height = 2000
          Left = 120
          Top = 1200
          Width = 8000
       End
       Begin MuseVB.DataGridView DataGridView1
          AllowAddNew = -1
          AllowDelete = 0
          AllowUpdate = -1
          Caption = "authors2"
          DataSource = "Recordset1"
          Height = 2000
          Left = 120
          Top = 3400
          Width = 8000
       End
       Begin MuseVB.AdoConnection Connection1
          ConnectionString = "Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;Integrated Security=SSPI"
          ConnectionTimeout = 15
          CursorLocation = 3
          DefaultDatabase = "pubs"
          Left = 120
          Provider = "SQLOLEDB"
          Tag = "conn"
          Top = 5600
       End
       Begin MuseVB.AdoRecordset Recordset1
          ActiveConnection = "Connection1"
          CursorLocation = 3
          CursorType = 3
          Left = 1880
          LockType = 3
          Source = "SELECT au_id, au_lname FROM authors"
          Tag = "rs"
          Top = 5600
       End
       Begin MuseVB.AdoCommand Command1
          ActiveConnection = "Connection1"
          CommandText = "SELECT COUNT(*) FROM authors"
          CommandTimeout = 30
          CommandType = 1
          Left = 3640
          Tag = "cmd"
          Top = 5600
       End
    End
    Attribute VB_Name = "Form1"
    Option Explicit
    Private Sub cmdOpen_Click()
        Connection1.ConnectionString = txtConnection.Text
        Connection1.Open
        Recordset1.Open
        If Not Recordset1.EOF Then
            Debug.Print Recordset1.Fields("au_lname").Value
        End If
        Debug.Print Recordset1.RecordCount
        Command1.CommandText = "SELECT COUNT(*) FROM authors"
        Debug.Print Command1.CommandTimeout
    End Sub
    Private Sub Connection1_ConnectComplete()
        Debug.Print "connected"
    End Sub
    Private Sub Recordset1_MoveComplete()
        Debug.Print Recordset1.AbsolutePosition
    End Sub
    Private Sub Recordset1_EndOfRecordset()
        Debug.Print "eof"
    End Sub
    Private Sub Command1_ExecuteComplete()
        Debug.Print "executed"
    End Sub
    """;

Check("data toolbox: ADO components + grid DataSource compile", () =>
{
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(DataToolboxFrm, "Form1",
            ModuleKind.Form) },
        "DataToolboxApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1"));
    var cs = result.GeneratedCSharp;
    foreach (var text in new[]
    {
        // Field types are the ADO runtime classes themselves.
        "public MuseVB.Ado.Connection Connection1 = null!;",
        "public MuseVB.Ado.Recordset Recordset1 = null!;",
        "public MuseVB.Ado.Command Command1 = null!;",
        "public MuseVB.WinForms.VbDataGrid DataGrid1 = null!;",
        "public MuseVB.WinForms.VbDataGrid DataGridView1 = null!;",
        "Connection1 = new MuseVB.Ado.Connection { Name = \"Connection1\" };",
        // Design-time properties assign directly.
        "Connection1.ConnectionString = \"Provider=SQLOLEDB;",
        "Connection1.Provider = \"SQLOLEDB\";",
        "Connection1.ConnectionTimeout = 15;",
        "Connection1.CursorLocation = 3;",
        "Connection1.DefaultDatabase = \"pubs\";",
        "Connection1.Tag = \"conn\";",
        "Connection1.Left = 120; // twips",
        "Recordset1.Source = \"SELECT au_id, au_lname FROM authors\";",
        "Recordset1.CursorType = 3;",
        "Recordset1.LockType = 3;",
        "Recordset1.CursorLocation = 3;",
        "Recordset1.Tag = \"rs\";",
        "Command1.CommandText = \"SELECT COUNT(*) FROM authors\";",
        "Command1.CommandType = 1;",
        "Command1.CommandTimeout = 30;",
        "Command1.Tag = \"cmd\";",
        "DataGridView1.Caption = \"authors2\";",
        "DataGridView1.AllowUserToAddRows = true;",
        "DataGridView1.AllowUserToDeleteRows = false;",
        "DataGridView1.ReadOnly = false;",
        // Name references wire to the component objects.
        "Recordset1.ActiveConnection = Connection1;",
        "Command1.ActiveConnection = Connection1;",
        "DataGrid1.DataSource = Recordset1;",
        "DataGridView1.DataSource = Recordset1;",
        // ADO events pass through under their ADO names.
        "Connection1.ConnectComplete += (s, e) => Connection1_ConnectComplete();",
        "Recordset1.MoveComplete += (s, e) => Recordset1_MoveComplete();",
        "Recordset1.EndOfRecordset += (s, e) => Recordset1_EndOfRecordset();",
        "Command1.ExecuteComplete += (s, e) => Command1_ExecuteComplete();",
        // VB code uses the components like ADODB variables.
        "Connection1.ConnectionString = txtConnection.Text;",
        "Connection1.Open",
        "Recordset1.Open",
        "Recordset1.EOF",
        "Recordset1.Fields.Item(\"au_lname\").Value",
        "Recordset1.RecordCount",
    })
        Assert(cs.Contains(text),
            $"generated C# should contain: {text}");
    Assert(!cs.Contains("(not mapped)"),
        "no Data property falls to the not-mapped comment");
    Assert(!cs.Contains("Controls.Add(Connection1)") &&
           !cs.Contains("Controls.Add(Recordset1)") &&
           !cs.Contains("Controls.Add(Command1)"),
        "ADO components stay in the tray, not the Controls tree");
    // References wire after the referenced components are
    // configured, ActiveConnection before grid DataSource.
    Assert(cs.IndexOf("Recordset1.ActiveConnection = Connection1;",
               StringComparison.Ordinal) >
           cs.IndexOf("Recordset1.Source =",
               StringComparison.Ordinal),
        "ActiveConnection wires after Recordset properties");
    Assert(cs.IndexOf("DataGrid1.DataSource = Recordset1;",
               StringComparison.Ordinal) >
           cs.IndexOf("Recordset1.ActiveConnection = Connection1;",
               StringComparison.Ordinal),
        "DataSource wires after ActiveConnection");
    Assert(result.UsesAdo,
        "UsesAdo set from MuseVB.Ado. field types (SqlClient publish)");
    Console.WriteLine($"     DataToolboxApp.dll {result.Dll.Length:N0} bytes");
});

Check("data toolbox: bad ActiveConnection/DataSource references error", () =>
{
    void ExpectError(string frm, string fragment)
    {
        try
        {
            VbCompiler.CompileProject(
                new[] { new ModuleInput(frm, "Form1",
                    ModuleKind.Form) },
                "DataBad", new CompileOptions(WinForms: true,
                    StartupForm: "Form1"));
            throw new InvalidOperationException(
                "expected CompileException containing: " + fragment);
        }
        catch (CompileException ex)
        {
            Assert(ex.Message.Contains(fragment), ex.Message);
        }
    }
    // Referenced component does not exist.
    ExpectError(DataToolboxFrm.Replace(
        "DataSource = \"Recordset1\"", "DataSource = \"Nope1\""),
        "DataGrid1.DataSource = \"Nope1\"");
    // Referenced component exists but is the wrong type.
    ExpectError(DataToolboxFrm.Replace(
        "DataSource = \"Recordset1\"", "DataSource = \"Connection1\""),
        "not a AdoRecordset");
    ExpectError(DataToolboxFrm.Replace(
        "ActiveConnection = \"Connection1\"",
        "ActiveConnection = \"Recordset1\""),
        "not a AdoConnection");
});



// ---- 4c. CommonDialog shim ----------------------------------------------
// MSComDlg.CommonDialog compiles to the built-in shim (no OCX, no
// placeholder, no win-x86), cdl* constants are built in, and the
// COMDLG32.OCX Object= reference is recognized as shim-only.

Check("commondialog: MSComDlg.CommonDialog shim compiles", () =>
{
    const string frm = """
        VERSION 5.00
        Object = "{F9043C85-F6F2-101A-A3C9-08002B2F8F29}#1.2#0"; "COMDLG32.OCX"
        Begin VB.Form Form1
           Caption = "CD"
           ClientHeight = 3000
           ClientWidth = 6000
           Begin VB.CommandButton cmdOpen
              Caption = "Open"
              Height = 420
              Left = 120
              Top = 120
              Width = 1600
           End
           Begin MSComDlg.CommonDialog CommonDialog1
              CancelError = -1
              DialogTitle = "Pick"
              Filter = "Text (*.txt)|*.txt|All (*.*)|*.*"
              FilterIndex = 2
              DefaultExt = "txt"
              InitDir = "C:\\"
              Flags = 4096
              Left = 120
              Top = 720
              _ExtentX = 847
              _ExtentY = 847
              _Version = 393216
           End
        End
        Attribute VB_Name = "Form1"
        Option Explicit
        Private Sub cmdOpen_Click()
            On Error GoTo Cancelled
            CommonDialog1.Flags = cdlOFNFileMustExist Or _
                                  cdlOFNAllowMultiselect
            CommonDialog1.ShowOpen
            Debug.Print CommonDialog1.FileName
            Debug.Print CommonDialog1.FileTitle
            CommonDialog1.Action = 3
            Debug.Print CommonDialog1.Color
            CommonDialog1.ShowFont
            Debug.Print CommonDialog1.FontName
            Debug.Print CommonDialog1.FontSize
            CommonDialog1.Copies = 2
            CommonDialog1.Orientation = cdlLandscape
            CommonDialog1.ShowPrinter
            CommonDialog1.HelpFile = "app.hlp"
            CommonDialog1.HelpCommand = cdlHelpContents
            CommonDialog1.ShowHelp
            Exit Sub
        Cancelled:
            If Err.Number = cdlCancel Then Debug.Print "cancelled"
        End Sub
        """;
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(frm, "Form1", ModuleKind.Form) },
        "CommonDialogApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1"));
    var cs = result.GeneratedCSharp;
    foreach (var text in new[]
    {
        "public MuseVB.WinForms.VbCommonDialog CommonDialog1 = null!;",
        "CommonDialog1.CancelError = true;",
        "CommonDialog1.DialogTitle = \"Pick\";",
        "CommonDialog1.FilterIndex = 2;",
        "CommonDialog1.ShowOpen();",
        "CommonDialog1.ShowFont();",
        "CommonDialog1.ShowPrinter();",
        "CommonDialog1.ShowHelp();",
        "CommonDialog1.Action = MuseVB.VB.CLng(3);",
        "32755",
    })
        Assert(cs.Contains(text),
            $"generated C# should contain: {text}");
    Assert(!cs.Contains("VbOcxPlaceholder") &&
           !cs.Contains("Controls.Add(CommonDialog1)"),
        "shim is a tray component, not an OCX placeholder");
    Assert(result.ActiveXDecision is null ||
           result.ActiveXDecision.RuntimeId == "win-x64",
        "CommonDialog does not force win-x86");
    Assert(CustomControlType.IsCommonDialogType(
               "MSComDlg.CommonDialog") &&
           !CustomControlType.IsExternalOcxType(
               "MSComDlg.CommonDialog"),
        "shim type is not external OCX");
    Assert(ProjectReference.TryParseVbpLine("Object",
               "{F9043C85-F6F2-101A-A3C9-08002B2F8F29}#1.2#0; " +
               "COMDLG32.OCX", out var reference) &&
           reference.IsCommonDialogShim,
        "COMDLG32.OCX Object= reference is shim-only");
});

// ---- 5. real ActiveX hosting -------------------------------------------
//
// Fixture model shaped like MSFlexGrid's type library. The Windows
// reader fills this same model from a real .ocx; everything below
// (wrapper generation, codegen, bitness, .frx) is headless.

static AxTypeLibrary FlexGridLibrary(AxBitness bitness) => new(
    "MSFlexGridLib",
    Guid.Parse("{5E9E78A0-531B-11CF-91F6-C2863C385E30}"),
    "1.0", "MSFLXGRD.OCX", bitness,
    new[]
    {
        new AxCoClass(
            "MSFlexGrid",
            Guid.Parse("{6266D3A0-531B-11CF-91F6-C2863C385E30}"),
            ProgId: "MSFlexGridLib.MSFlexGrid",
            DefaultInterface: "IMSFlexGrid",
            EventInterface: "DMSFlexGridEvents",
            EventInterfaceId:
                Guid.Parse("{6266D3A1-531B-11CF-91F6-C2863C385E30}"),
            Properties: new[]
            {
                new AxProperty("Rows", 13, AxType.Long),
                new AxProperty("Cols", 14, AxType.Long),
                new AxProperty("Text", 0, AxType.String,
                    IsDefault: true),
                new AxProperty("TextMatrix", 31, AxType.String,
                    IndexParameters: new[]
                    {
                        new AxParameter("Row", AxType.Long),
                        new AxParameter("Col", AxType.Long),
                    }),
                new AxProperty("BackColor", -501,
                    new AxType(AxVarType.UInt32, "OLE_COLOR")),
                new AxProperty("Font", -512,
                    new AxType(AxVarType.Dispatch, "IFontDisp")),
                new AxProperty("Enabled", -514, AxType.Boolean),
                new AxProperty("AllowUserResizing", 47,
                    new AxType(AxVarType.Long,
                        "MSFlexGridLib.AllowUserResizeSettings")),
                new AxProperty("FixedRows", 15, AxType.Long),
            },
            Methods: new[]
            {
                new AxMethod("AddItem", 30, AxType.Void, new[]
                {
                    new AxParameter("Item", AxType.String),
                    new AxParameter("Index", AxType.Variant,
                        Optional: true),
                }),
                new AxMethod("RemoveItem", 32, AxType.Void, new[]
                {
                    new AxParameter("Index", AxType.Long),
                }),
                new AxMethod("Clear", 33, AxType.Void),
            },
            Events: new[]
            {
                new AxEvent("Click", -600, IsDefault: true),
                new AxEvent("DblClick", -601),
                new AxEvent("RowColChange", 69),
                new AxEvent("BeforeEdit", 70, new[]
                {
                    new AxParameter("Row", AxType.Long),
                    new AxParameter("Cancel",
                        new AxType(AxVarType.Boolean, ByRef: true)),
                }),
            }),
    });

const string FlexGridFrm = """
    VERSION 5.00
    Object = "{5E9E78A0-531B-11CF-91F6-C2863C385E30}#1.0#0"; "MSFLXGRD.OCX"
    Begin VB.Form Form1
       Caption = "Grid"
       ClientHeight = 4000
       ClientWidth = 6000
       Begin MSFlexGridLib.MSFlexGrid grid
          Height = 2000
          Left = 120
          Top = 120
          Width = 4000
          Rows = 5
          Cols = 3
          FixedRows = 1
          _ExtentX = 7056
          _ExtentY = 3528
       End
    End
    Option Explicit
    Private Sub Form_Load()
        grid.TextMatrix(0, 0) = "Name"
        grid.AddItem "Alpha"
        grid.Rows = 6
        Debug.Print grid.TextMatrix(0, 0)
        Debug.Print grid.Rows
    End Sub
    Private Sub grid_Click()
        Debug.Print "clicked"
    End Sub
    Private Sub grid_BeforeEdit(Row As Long, Cancel As Boolean)
        Cancel = True
    End Sub
    """;

Check("activex: wrapper generation snapshot (fixture model)", () =>
{
    var library = FlexGridLibrary(AxBitness.X86);
    var wrapper = AxWrapperGenerator.Generate(
        library, library.Classes[0]);
    foreach (var text in new[]
    {
        "namespace MuseVB.ActiveX.Generated",
        "public sealed class AxMSFlexGrid : MuseVB.WinForms.VbAxHost",
        "base(\"{6266d3a0-531b-11cf-91f6-c2863c385e30}\"",
        // OCX file + bitness for the runtime missing-OCX
        // Korean message (regsvr32 guidance).
        "\"MSFLXGRD.OCX\", 32)",
        "public int Rows",
        "GetOcxProperty(\"Rows\", 13)",
        "SetOcxProperty(\"Rows\", 13, value, 3)",
        "public string get_TextMatrix(int row, int col)",
        "public void set_TextMatrix(int row, int col, string value)",
        "public void AddItem(string item, object index = null)",
        "InvokeOcxMethod(\"AddItem\", 30",
        "public delegate void ClickEventHandler();",
        "public new event ClickEventHandler? Click;",
        "public delegate void BeforeEditEventHandler(int row, ref bool cancel);",
        "case -600: // Click",
        "case 70: // BeforeEdit",
        // Extender/host members are not regenerated.
        // (BackColor/Enabled/Font: Font is an OCX property and is
        // generated as object; BackColor/Enabled are extender.)
    })
        Assert(wrapper.Contains(text),
            $"wrapper should contain: {text}");
    Assert(!wrapper.Contains("public int BackColor"),
        "BackColor stays the host OLE member");
    Assert(!wrapper.Contains("public bool Enabled"),
        "Enabled stays the WinForms extender member");
    Assert(wrapper.Contains("public new object Font"),
        "OCX Font property generated (hides Control.Font)");
});

Check("activex: real wrapper compiles + typed wiring + win-x86", () =>
{
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(FlexGridFrm, "Form1",
            ModuleKind.Form) },
        "FlexGridApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[]
            {
                FlexGridLibrary(AxBitness.X86),
            }));
    var cs = result.GeneratedCSharp;
    foreach (var text in new[]
    {
        "MuseVB.ActiveX.Generated.AxMSFlexGrid grid",
        "grid.Rows = 5;",
        "grid.Cols = 3;",
        "grid.set_TextMatrix(MuseVB.VB.CLng(0), MuseVB.VB.CLng(0), \"Name\");",
        "grid.AddItem(\"Alpha\");",
        "grid.Click += () =>",
        "grid.BeforeEdit += (int __e0, ref bool __e1) =>",
        "class AxMSFlexGrid",
    })
        Assert(cs.Contains(text), $"generated C# should contain: {text}");
    Assert(!cs.Contains("VbOcxPlaceholder grid"),
        "real wrapper, not placeholder");
    Assert(result.ActiveXDecision?.RuntimeId == "win-x86",
        "32-bit OCX -> win-x86 made exe");
    Assert(result.Warnings is null or { Count: 0 },
        "no placeholder warning when model present");
    Console.WriteLine($"     FlexGridApp.dll {result.Dll.Length:N0} bytes, " +
                      result.ActiveXDecision!.Reason);
});

Check("activex: 64-bit OCX stays win-x64; mixed bitness errors", () =>
{
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(FlexGridFrm, "Form1",
            ModuleKind.Form) },
        "FlexGrid64",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[]
            {
                FlexGridLibrary(AxBitness.X64),
            }));
    Assert(result.ActiveXDecision?.RuntimeId == "win-x64",
        "64-bit OCX -> win-x64");

    var other = new AxTypeLibrary("AcmeLib", Bitness: AxBitness.X64,
        CoClasses: new[]
        {
            new AxCoClass("Widget", Guid.NewGuid()),
        });
    var mixedFrm = FlexGridFrm.Replace(
        "Begin MSFlexGridLib.MSFlexGrid grid",
        "Begin AcmeLib.Widget widget\n" +
        "      Height = 300\n      Left = 120\n      Top = 2400\n" +
        "      Width = 2000\n   End\n" +
        "   Begin MSFlexGridLib.MSFlexGrid grid");
    try
    {
        VbCompiler.CompileProject(
            new[] { new ModuleInput(mixedFrm, "Form1",
                ModuleKind.Form) },
            "MixedApp",
            new CompileOptions(WinForms: true, StartupForm: "Form1",
                ActiveXTypeLibraries: new[]
                {
                    FlexGridLibrary(AxBitness.X86), other,
                }));
        throw new InvalidOperationException(
            "expected mixed-bitness CompileException");
    }
    catch (CompileException ex)
    {
        Assert(ex.Message.Contains("Mixed OCX bitness"),
            ex.Message);
    }
});

Check("activex: no model -> placeholder + warning (not silent)", () =>
{
    var commonOnlyFrm = FlexGridFrm
        .Replace("grid.TextMatrix(0, 0) = \"Name\"", "grid.Caption = \"x\"")
        .Replace("grid.AddItem \"Alpha\"", "grid.Visible = True")
        .Replace("grid.Rows = 6", "grid.Enabled = True")
        .Replace("Debug.Print grid.TextMatrix(0, 0)",
                 "Debug.Print grid.Caption")
        .Replace("Debug.Print grid.Rows", "Debug.Print grid.Width")
        .Replace("Private Sub grid_BeforeEdit(Row As Long, Cancel As Boolean)\n        Cancel = True\n    End Sub",
                 "");
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(commonOnlyFrm, "Form1",
            ModuleKind.Form) },
        "FlexGridPlaceholder",
        new CompileOptions(WinForms: true, StartupForm: "Form1"));
    Assert(result.GeneratedCSharp.Contains("VbOcxPlaceholder grid"),
        "placeholder fallback without model");
    Assert(result.Warnings is { Count: > 0 } &&
           result.Warnings[0].Contains("placeholder"),
        "placeholder fallback warns");
    Assert(result.ActiveXDecision?.RuntimeId == "win-x64",
        "no hosted OCX -> default win-x64");
});

Check("activex: PE bitness detection + project decision", () =>
{
    static byte[] Pe(ushort machine)
    {
        var bytes = new byte[0x100];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }
    Assert(PeBitness.Read(Pe(0x014c)) == AxBitness.X86, "i386");
    Assert(PeBitness.Read(Pe(0x8664)) == AxBitness.X64, "amd64");
    Assert(PeBitness.Read(Pe(0xAA64)) == AxBitness.Arm64, "arm64");
    Assert(PeBitness.Read(new byte[] { 1, 2, 3 }) ==
           AxBitness.Unknown, "garbage -> unknown");
    Assert(PeBitness.Read(Array.Empty<byte>()) ==
           AxBitness.Unknown, "empty -> unknown");

    Assert(AxProjectBitness.Decide(
               Array.Empty<(string, AxBitness)>()).RuntimeId ==
           "win-x64", "no OCX -> win-x64");
    Assert(AxProjectBitness.Decide(new[]
               { ("A", AxBitness.X86) }).RuntimeId == "win-x86",
        "32-bit -> win-x86");
    var assumed = AxProjectBitness.Decide(new[]
        { ("A", AxBitness.Unknown) });
    Assert(assumed.RuntimeId == "win-x86" &&
           assumed.AssumedLegacy32Bit,
        "unknown -> assumed 32-bit, stated");
    try
    {
        AxProjectBitness.Decide(new[]
        {
            ("A", AxBitness.X86), ("B", AxBitness.X64),
        });
        throw new InvalidOperationException("expected mix error");
    }
    catch (CompileException ex)
    {
        Assert(ex.Message.Contains("Mixed OCX bitness"), ex.Message);
    }
    Assert(AxProjectBitness.DesignerPlaceholderReason(
               AxBitness.X86, AxBitness.X86) is null,
        "matching designer bitness hosts");
    Assert(AxProjectBitness.DesignerPlaceholderReason(
               AxBitness.X86, AxBitness.X64) is { } reason &&
           reason.Contains("win-x86"),
        "mismatch reason guides to win-x86 IDE");
    // RID plumbing: deps.json + publish arguments + temp project.
    Assert(VbCompiler.DepsJson("App", Array.Empty<string>(),
               "win-x86").Contains("v10.0/win-x86"),
        "deps.json win-x86");
    var publish = DeploymentPublish.PublishArguments(
        DeploymentMode.SingleFile, "App.csproj", "out", "win-x86");
    Assert(publish.Contains("win-x86") &&
           !publish.Contains("win-x64"), "publish -r win-x86");
    Assert(DeploymentPublish.ProjectXml("App", "r.dll", "w.dll",
               null, "win-x86")
           .Contains("<PlatformTarget>x86</PlatformTarget>"),
        "temp project PlatformTarget x86");
});

Check("activex: .frx property bag round-trip + frm bridge", () =>
{
    var bag = new FrxPropertyBag();
    bag.Set("Rows", FrxValue.OfLong(5));
    bag.Set("Enabled", FrxValue.OfBool(true));
    bag.Set("Caption", FrxValue.OfString("그리드 \"x\""));
    bag.Set("Ratio", FrxValue.OfSingle(1.5f));
    bag.Set("Scale", FrxValue.OfDouble(2.25));
    bag.Set("BackColor", FrxValue.OfColor(unchecked((int)0x80000005)));
    bag.Set("When", FrxValue.OfDate(new DateTime(2026, 12, 13)));
    bag.Set("Price", FrxValue.OfCurrency(12.34m));
    bag.Set("Picture", FrxValue.OfOpaque(new byte[] { 1, 2, 3 }));
    var parsed = FrxPropertyBag.TryParse(bag.ToBytes())
        ?? throw new InvalidOperationException("bag did not parse");
    Assert(parsed.Find("Rows")!.Value is 5, "long round-trip");
    Assert(parsed.Find("Enabled")!.Value is true, "bool round-trip");
    Assert(parsed.Find("Caption")!.Value is "그리드 \"x\"",
        "string round-trip");
    Assert(parsed.Find("Ratio")!.Value is 1.5f, "single round-trip");
    Assert(parsed.Find("Scale")!.Value is 2.25, "double round-trip");
    Assert(parsed.Find("BackColor")!.Value is
           unchecked((int)0x80000005), "color round-trip");
    Assert(parsed.Find("Price")!.Value is 12.34m,
        "currency round-trip");
    Assert(parsed.Find("Picture")!.Value is byte[] { Length: 3 },
        "opaque round-trip");
    Assert(FrxPropertyBag.TryParse(new byte[] { 9, 9, 9 }) is null,
        "non-bag bytes are opaque, not misparsed");

    // .frm bridge: control lines -> bag -> control lines.
    var doc = FrmParser.Parse(FlexGridFrm);
    var grid = doc.FindControl("grid")!;
    var fromControl = FrxPropertyBag.FromControl(grid,
        FlexGridLibrary(AxBitness.X86).Classes[0]);
    Assert(fromControl.Find("Rows")!.Value is 5,
        "frm Rows into bag");
    var target = new FrmControl("MSFlexGridLib.MSFlexGrid", "grid2");
    fromControl.ApplyToControl(target);
    Assert(target.GetInt("Rows") == 5 && target.GetInt("Cols") == 3,
        "bag back onto frm control");

    // .frx blob slicing by offset.
    var (frx, firstOffset) = FrxFile.AppendBlob(
        Array.Empty<byte>(), new byte[] { 10, 20, 30 });
    var (frx2, secondOffset) = FrxFile.AppendBlob(
        frx, new byte[] { 40, 50 });
    Assert(firstOffset == 0 && secondOffset == 3, "append offsets");
    Assert(FrxFile.ReadBlob(frx2, 0, new[] { 0, 3 })!
               .SequenceEqual(new byte[] { 10, 20, 30 }),
        "blob slice to next offset");
    Assert(FrxFile.ParseOffset("08CA") == 0x08CA, "hex offset");
    Assert(FrxFile.FormatOffset(0x08CA) == "08CA", "offset format");

    // Genuine VB6 OleObjectBlob entries are length-prefixed; the
    // persist payload is tried first (F1Book design-time sheet
    // state, 2026-12-14), raw MuseVB stream second.
    var payload = new byte[] { 9, 8, 7, 6, 5 };
    var prefixed = BitConverter.GetBytes(payload.Length)
        .Concat(payload).ToArray();
    var candidates = OleObjectBlob.Candidates(prefixed);
    Assert(candidates.Count == 2 &&
           candidates[0].SequenceEqual(payload) &&
           candidates[1].SequenceEqual(prefixed),
        "length-prefixed blob: payload first, raw second");
    var prefixedTotal = BitConverter
        .GetBytes(payload.Length + 4).Concat(payload).ToArray();
    Assert(OleObjectBlob.Candidates(prefixedTotal)[0]
               .SequenceEqual(payload),
        "total-size prefix also stripped");
    var trailing = prefixed.Concat(new byte[] { 1, 1, 1 })
        .ToArray();
    Assert(OleObjectBlob.Candidates(trailing)
               .Any(c => c.SequenceEqual(payload)),
        "trailing bytes: declared-size payload offered");
    Assert(OleObjectBlob.Candidates(payload)[0]
               .SequenceEqual(payload),
        "raw MuseVB blob tried as-is");

    // Persistence fallback forms (fpSpread stream Save E_FAIL,
    // 2026-12-14): IPersistStorage compound files are
    // recognised raw or VB6-prefixed; IPersistFile vendor
    // bytes are MuseVB-tagged so load routes them back to
    // IPersistFile, never to the stream.
    var compound = new byte[]
        { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 1, 2 };
    Assert(OleObjectBlob.IsCompoundFile(compound),
        "compound file recognised");
    Assert(OleObjectBlob.CompoundPayload(
               BitConverter.GetBytes(compound.Length)
                   .Concat(compound).ToArray())!
               .SequenceEqual(compound),
        "prefixed compound payload stripped");
    Assert(!OleObjectBlob.IsCompoundFile(payload),
        "stream payload is not compound");
    var wrapped = OleObjectBlob.WrapFileState(payload);
    Assert(OleObjectBlob.UnwrapFileState(wrapped)!
               .SequenceEqual(payload),
        "IPersistFile state round-trips through tag");
    Assert(OleObjectBlob.UnwrapFileState(payload) is null,
        "untagged blob is not file state");
    Assert(OleObjectBlob.Fingerprint(payload) !=
           OleObjectBlob.Fingerprint(compound) &&
           OleObjectBlob.Fingerprint(null) == "none",
        "blob fingerprints distinguish content");
});

Check("activex: vendor save/load discovery + blob round-trip", () =>
{
    // F1Book shape: Write(FileName, FileType As Integer) /
    // Read(FileName, pFileType As Integer) — the pair that
    // carries cell data when the bag does not and stream
    // Save faults. TTF160 declares Read's pFileType ByRef
    // (VB6 default); rejecting ByRef left no vendor pair
    // at all and internal-edit state was never captured
    // (user log 2026-12-16), so ByRef scalars are filled
    // and read back instead.
    var f1 = new AxCoClass("F1Book", Guid.NewGuid(),
        Methods: new[]
        {
            new AxMethod("Write", 100, AxType.Long, new[]
            {
                new AxParameter("FileName", AxType.String),
                new AxParameter("FileType",
                    new AxType(AxVarType.Short)),
            }),
            new AxMethod("Read", 101, AxType.Long, new[]
            {
                new AxParameter("pFileName", AxType.String),
                new AxParameter("pFileType",
                    new AxType(AxVarType.Short, ByRef: true)),
            }),
            // Decoys: never persistence candidates.
            new AxMethod("PrintToFile", 102, AxType.Void, new[]
            {
                new AxParameter("FileName", AxType.String),
            }),
            new AxMethod("SaveDialog", 103, AxType.Void),
        });
    // No library constants => NO guessing: guessed Write
    // types produced no file and Write(<file.xls>, 4)
    // killed the IDE (2026-12-16). Bag fallback applies.
    var found = VendorStateDiscovery.Discover(f1,
        out var noGuessNotes);
    Assert(found.Count == 0 &&
           noGuessNotes.Any(n => n.Contains("not guessing")),
        "unnamed FileType not guessed, diagnostic says why");
    // Scoring: the tiny text export must never beat a
    // workbook payload, however early it was produced.
    var tinyText = System.Text.Encoding.ASCII.GetBytes(
        "sheet2-input\t\r\n");
    var workbook = new byte[512];
    workbook[0] = 0xD0; workbook[1] = 0xCF;
    workbook[2] = 0x11; workbook[3] = 0xE0;
    workbook[4] = 0xA1; workbook[5] = 0xB1;
    workbook[6] = 0x1A; workbook[7] = 0xE1;
    Assert(VendorStateScoring.Score(workbook, "state.xls") >
               VendorStateScoring.Score(tinyText, "state") &&
           VendorStateScoring.IsStrong(workbook, "state.xls") &&
           !VendorStateScoring.IsStrong(tinyText, "state.txt") &&
           VendorStateScoring.Score(
               new byte[256], "state.vts") >
               VendorStateScoring.Score(tinyText, "state.txt"),
        "workbook payload outscores tiny text export");
    // Exact-token names only: enum-typed FileType uses a
    // member whose name contains the literal VTS/XLS/XLSX
    // token. Broad format words are decoys here — Excel,
    // FormulaOne (value 5, the Write(<file.vts>, 5) hang)
    // and NativeWorkbook must never be chosen.
    var enumLib = new AxTypeLibrary("TTF160",
        CoClasses: new[]
        {
            new AxCoClass("F1Book", Guid.NewGuid(),
                Methods: new[]
                {
                    new AxMethod("Write", 100, AxType.Long,
                        new[]
                        {
                            new AxParameter("FileName",
                                AxType.String),
                            new AxParameter("FileType",
                                new AxType(AxVarType.Short,
                                    EnumName: "F1FileType")),
                        }),
                    new AxMethod("Read", 101, AxType.Long,
                        new[]
                        {
                            new AxParameter("pFileName",
                                AxType.String),
                            new AxParameter("pFileType",
                                new AxType(AxVarType.Short,
                                    ByRef: true,
                                    EnumName: "F1FileType")),
                        }),
                }),
        },
        Enums: new[]
        {
            new AxEnum("F1FileType", new[]
            {
                new AxEnumMember("F1FileTabbedText", 3),
                new AxEnumMember("F1FileExcel", 2),
                new AxEnumMember("F1FileFormulaOne", 5),
                new AxEnumMember("F1FileHTML", 6),
                new AxEnumMember("F1FileNativeWorkbook", 7),
                new AxEnumMember("F1FileXLS", 8),
                new AxEnumMember("F1FileVTS", 1),
            }),
        });
    var enumFound = VendorStateDiscovery.Discover(
        enumLib, enumLib.Classes[0], out _);
    Assert(enumFound.Count == 1 &&
           enumFound[0].SaveAttempts.Count == 1 &&
           enumFound[0].SaveAttempts[0][1].IntValue == 1 &&
           enumFound[0].SaveAttempts[0][1].ToObject("x")
               is short &&
           enumFound[0].LoadAttempts.Count == 1 &&
           enumFound[0].LoadAttempts[0][1].ByRef &&
           enumFound[0].SaveAttempts[0][0].Extension ==
               ".vts",
        "only exact VTS-token constant tried once, " +
        "broad names (Excel/FormulaOne=5/Workbook) ignored");

    // 2026-12-16 audit: a realistic native .vts (2 KiB,
    // ~20% binary, no OLE magic) scored ~570 — never
    // "strong" — so capture always ran .xls next and its
    // OLE magic discarded the native workbook; failing
    // that, all ~17 attempts ran every capture. A binary
    // workbook-extension payload is strong; a text export
    // merely carrying our .vts filename is not.
    var nativeVts = new byte[2048];
    for (var i = 0; i < nativeVts.Length; i++)
        nativeVts[i] = i % 5 == 0 ? (byte)0 : (byte)'A';
    var textNamedVts = System.Text.Encoding.ASCII.GetBytes(
        string.Join("\t", Enumerable.Repeat("cell", 512)));
    // Any workbook file stops the search (2026-12-16:
    // F1Book died on the later .htm attempt), even a
    // small/text-like one; a .txt export never does.
    Assert(VendorStateScoring.IsStrong(nativeVts,
               "state.vts") &&
           VendorStateScoring.IsStrong(textNamedVts,
               "state.vts") &&
           VendorStateScoring.IsStrong(
               new byte[] { 1 }, "state.xls") &&
           !VendorStateScoring.IsStrong(nativeVts,
               "state.txt") &&
           !VendorStateScoring.IsStrong(
               Array.Empty<byte>(), "state.vts"),
        "any workbook file is strong, text export is not");
    Assert(enumFound[0].SaveAttempts.All(a =>
               a[0].Extension == ".vts"),
        "single exact-token attempt, no HTML/text probe");

    // Broad format words alone reject the pair: a library
    // naming only Excel/FormulaOne/NativeWorkbook/HTML
    // values (the F1Book shape that hung on value 5) gets
    // NO vendor attempt; the property bag fallback applies
    // and the diagnostic names the exact-token rule.
    var broadLib = new AxTypeLibrary("TTF160",
        CoClasses: enumLib.Classes,
        Enums: new[]
        {
            new AxEnum("F1FileType", new[]
            {
                new AxEnumMember("F1FileExcel", 2),
                new AxEnumMember("F1FileFormulaOne", 5),
                new AxEnumMember("F1FileNativeWorkbook", 7),
                new AxEnumMember("F1FileHTML", 6),
            }),
        });
    var broadFound = VendorStateDiscovery.Discover(
        broadLib, broadLib.Classes[0], out var broadNotes);
    Assert(broadFound.Count == 0 &&
           broadNotes.Any(n => n.Contains("exact") &&
               n.Contains("VTS/XLS/XLSX")),
        "broad format names alone: no vendor attempt, " +
        "diagnostic says exact-token rule: " +
        string.Join(" | ", broadNotes));

    // A bare type-library default is an unnamed value: it
    // is accepted only when an exact-token constant
    // carries that same value.
    AxTypeLibrary DefaultLib(int defaultValue) =>
        new("Defaults",
            CoClasses: new[]
            {
                new AxCoClass("Grid", Guid.NewGuid(),
                    Methods: new[]
                    {
                        new AxMethod("Write", 100,
                            AxType.Long, new[]
                            {
                                new AxParameter("FileName",
                                    AxType.String),
                                new AxParameter("FileType",
                                    new AxType(
                                        AxVarType.Short,
                                        EnumName:
                                            "GridFileType"),
                                    Optional: true,
                                    DefaultValue:
                                        defaultValue,
                                    HasDefault: true),
                            }),
                        new AxMethod("Read", 101,
                            AxType.Long, new[]
                            {
                                new AxParameter("FileName",
                                    AxType.String),
                                new AxParameter("FileType",
                                    new AxType(
                                        AxVarType.Short,
                                        EnumName:
                                            "GridFileType"),
                                    Optional: true,
                                    DefaultValue:
                                        defaultValue,
                                    HasDefault: true),
                            }),
                    }),
            },
            Enums: new[]
            {
                new AxEnum("GridFileType", new[]
                {
                    new AxEnumMember("GridFileVTS", 1),
                    new AxEnumMember("GridFileWorkbook", 5),
                }),
            });
    var defaultOkLib = DefaultLib(1);
    var defaultOk = VendorStateDiscovery.Discover(
        defaultOkLib, defaultOkLib.Classes[0], out _);
    Assert(defaultOk.Count == 1 &&
           defaultOk[0].SaveAttempts[0][1].IntValue == 1 &&
           defaultOk[0].SaveAttempts[0][0].Extension ==
               ".vts",
        "default matching exact VTS constant accepted");
    var defaultBadLib = DefaultLib(5);
    var defaultBad = VendorStateDiscovery.Discover(
        defaultBadLib, defaultBadLib.Classes[0],
        out var defaultBadNotes);
    Assert(defaultBad.Count == 0 &&
           defaultBadNotes.Any(n =>
               n.Contains("VTS/XLS/XLSX")),
        "bare default 5 (broad Workbook name only) " +
        "rejected, no vendor attempt");

    // Restore ordering must match the type value at its
    // own index: Save(file, FileType=2, Version=1) used to
    // promote every Load(file, FileType, Version=1)
    // attempt (all contain int 1), restoring type 1 first.
    var polluted = new VendorCaptureCandidate(
        "SaveToFile", 10,
        new[]
        {
            new[]
            {
                VendorArg.FilePath(extension: ".xls"),
                VendorArg.Int(2), VendorArg.Int(1),
            },
        },
        "LoadFromFile", 11,
        new[]
        {
            new[]
            {
                VendorArg.FilePath(), VendorArg.Int(1),
                VendorArg.Int(1),
            },
            new[]
            {
                VendorArg.FilePath(), VendorArg.Int(2),
                VendorArg.Int(1),
            },
        });
    var ordered = VendorRestore.OrderAttempts(polluted,
        polluted.SaveAttempts[0], "state.xls");
    Assert(ordered[0][1].IntValue == 2 &&
           ordered[0][0].Extension == ".xls",
        "restore tries winning type first despite " +
        "unrelated int parameter");

    // Enum values differing from F1Book's: extension pairs
    // by the exact token in the NAME, not by number
    // (0=XLS, 1=Text, 2=VTS must not write .vts for the
    // XLS value or .xls for the VTS value).
    var swappedLib = new AxTypeLibrary("Swapped",
        CoClasses: new[]
        {
            new AxCoClass("Grid", Guid.NewGuid(),
                Methods: new[]
                {
                    new AxMethod("Write", 100, AxType.Long,
                        new[]
                        {
                            new AxParameter("FileName",
                                AxType.String),
                            new AxParameter("FileType",
                                new AxType(AxVarType.Short,
                                    EnumName: "GridFileType")),
                        }),
                    new AxMethod("Read", 101, AxType.Long,
                        new[]
                        {
                            new AxParameter("FileName",
                                AxType.String),
                            new AxParameter("FileType",
                                new AxType(AxVarType.Short,
                                    EnumName: "GridFileType")),
                        }),
                }),
        },
        Enums: new[]
        {
            new AxEnum("GridFileType", new[]
            {
                new AxEnumMember("GridFileXLS", 0),
                new AxEnumMember("GridFileText", 1),
                new AxEnumMember("GridFileVTS", 2),
            }),
        });
    var swapped = VendorStateDiscovery.Discover(
        swappedLib, swappedLib.Classes[0], out _);
    Assert(swapped.Count == 1 &&
           swapped[0].SaveAttempts.Count == 1 &&
           swapped[0].SaveAttempts[0][1].IntValue == 2 &&
           swapped[0].SaveAttempts[0][0].Extension == ".vts",
        "enum extension paired by exact token, not value: " +
        string.Join(", ", swapped[0].SaveAttempts.Take(3)
            .Select(a => $"{a[1].IntValue}/{a[0].Extension}")));

    // ByRef scalars generally: filename string, boolean and
    // a defaulted numeric all fill + read back; only
    // array/object shapes stay rejected (below).
    var byRefScalars = new AxCoClass("ByRefScalars",
        Guid.NewGuid(), Methods: new[]
        {
            new AxMethod("SaveToFile", 300, AxType.Boolean,
                new[]
                {
                    new AxParameter("FileName",
                        new AxType(AxVarType.String,
                            ByRef: true)),
                    new AxParameter("DataOnly",
                        new AxType(AxVarType.Boolean,
                            ByRef: true)),
                    new AxParameter("Version",
                        new AxType(AxVarType.Long,
                            ByRef: true),
                        Optional: true, DefaultValue: 3,
                        HasDefault: true),
                }),
            new AxMethod("LoadFromFile", 301, AxType.Boolean,
                new[]
                {
                    new AxParameter("FileName",
                        new AxType(AxVarType.String,
                            ByRef: true)),
                }),
        });
    var byRefFound = VendorStateDiscovery.Discover(byRefScalars);
    Assert(byRefFound.Count == 1 &&
           byRefFound[0].SaveAttempts[0].All(a => a.ByRef) &&
           byRefFound[0].SaveAttempts[0][0].DispatchHint ==
               (8 | 0x4000) &&
           byRefFound[0].SaveAttempts[0][1].DispatchHint ==
               (11 | 0x4000) &&
           byRefFound[0].SaveAttempts[0][2].IntValue == 3 &&
           byRefFound[0].SaveAttempts[0][2].DispatchHint ==
               (3 | 0x4000) &&
           byRefFound[0].LoadAttempts[0][0].ByRef,
        "ByRef string/bool/defaulted long scalars discovered");

    // fpSpread shape: SaveToFile(FileName, DataOnly) As Boolean.
    var spread = new AxCoClass("fpSpread", Guid.NewGuid(),
        Methods: new[]
        {
            new AxMethod("SaveToFile", 200, AxType.Boolean, new[]
            {
                new AxParameter("FileName", AxType.String),
                new AxParameter("DataOnly", AxType.Boolean),
            }),
            new AxMethod("LoadFromFile", 201, AxType.Boolean,
                new[]
                {
                    new AxParameter("FileName", AxType.String),
                }),
        });
    var spreadFound = VendorStateDiscovery.Discover(spread);
    Assert(spreadFound.Count == 1 &&
           spreadFound[0].SaveAttempts.Count == 1 &&
           spreadFound[0].SaveAttempts[0][1].Kind ==
               VendorArg.BoolKind,
        "fpSpread SaveToFile/LoadFromFile discovered");

    // Lone save without load, and object-parameter save, do
    // not round-trip: no candidate.
    var lone = new AxCoClass("Lone", Guid.NewGuid(),
        Methods: new[]
        {
            new AxMethod("SaveToFile", 1, AxType.Boolean, new[]
            {
                new AxParameter("FileName", AxType.String),
            }),
        });
    Assert(VendorStateDiscovery.Discover(lone).Count == 0,
        "lone save method is not a candidate");

    // Discovery verdicts for the Output log: half-present and
    // signature-rejected pairs say why, instead of silence.
    var loneFound = VendorStateDiscovery.Discover(lone,
        out var loneNotes);
    Assert(loneFound.Count == 0 && loneNotes.Any(n =>
               n.Contains("only SaveToFile exists")),
        "lone pair diagnostic: " + string.Join(" | ", loneNotes));
    var rejected = new AxCoClass("Rejected", Guid.NewGuid(),
        Methods: new[]
        {
            new AxMethod("Write", 1, AxType.Long, new[]
            {
                new AxParameter("FileName", AxType.String),
                // ByRef does not rescue an object parameter:
                // only ByRef scalars are fillable.
                new AxParameter("Stream",
                    new AxType(AxVarType.Dispatch,
                        ByRef: true)),
            }),
            new AxMethod("Read", 2, AxType.Long, new[]
            {
                new AxParameter("FileName", AxType.String),
            }),
        });
    Assert(VendorStateDiscovery.Discover(rejected,
               out var rejectedNotes).Count == 0 &&
           rejectedNotes.Any(n => n.Contains("rejected") &&
               n.Contains("Stream")),
        "rejected pair diagnostic: " +
        string.Join(" | ", rejectedNotes));

    // Blob wrap/unwrap round-trips payload + restore recipe.
    var state = new VendorStateBlob("Write", "Read", "state.vts",
        enumFound[0].LoadAttempts, new byte[] { 1, 2, 3, 4 },
        LoadDispId: 101);
    var blob = OleObjectBlob.WrapVendorState(state);
    var back = OleObjectBlob.UnwrapVendorState(blob)!;
    Assert(back.SaveMethod == "Write" &&
           back.LoadMethod == "Read" &&
           back.FileName == "state.vts" &&
           back.Payload.SequenceEqual(state.Payload) &&
           back.LoadAttempts.Count ==
               state.LoadAttempts.Count &&
           back.LoadAttempts[0][1].IntValue == 1 &&
           back.LoadAttempts[0][1].ByRef &&
           back.LoadAttempts[0][1].DispatchHint ==
               (2 | 0x4000) &&
           !back.LoadAttempts[0][0].ByRef &&
           back.LoadDispId == 101,
        "vendor state blob round-trips incl. ByRef " +
        "pFileType and load DispId");
    // Older blob (no trailing DispId): payload intact,
    // DispId 0 = restore by name.
    var oldBack = OleObjectBlob.UnwrapVendorState(
        blob[..^4])!;
    Assert(oldBack.LoadDispId == 0 &&
           oldBack.Payload.SequenceEqual(state.Payload),
        "pre-DispId vendor blob still reads");
    Assert(OleObjectBlob.UnwrapVendorState(
               OleObjectBlob.WrapFileState(state.Payload)) is null,
        "file-tagged blob is not vendor state");
    Assert(OleObjectBlob.UnwrapVendorState(
               blob[..^6]) is null,
        "truncated vendor blob rejected, not thrown");

    // Sheet-cell dispatch state (2026-12-16): F1Book vendor
    // rejected + no bag + helper gated off, so cells ride
    // in a 'C'-tagged blob and replay by dispatch.
    var cells = new SheetCellBlob(2, 2,
        new[] { "Sheet1", "데이터" },
        new[]
        {
            new SheetCellEntry(1, 1, 1,
                SheetCellEntry.EntryKind, "제목"),
            new SheetCellEntry(2, 3, 2,
                SheetCellEntry.EntryKind, "=SUM(A1:A2)"),
            new SheetCellEntry(2, 4, 2,
                SheetCellEntry.NumberKind, RealValue: 42.5),
        });
    var cellBlob = OleObjectBlob.WrapSheetCells(cells);
    var cellBack = OleObjectBlob.UnwrapSheetCells(cellBlob)!;
    Assert(cellBack.NumSheets == 2 &&
           cellBack.ActiveSheet == 2 &&
           cellBack.SheetNames.SequenceEqual(cells.SheetNames) &&
           cellBack.Entries.Count == 3 &&
           cellBack.Entries[0].TextValue == "제목" &&
           cellBack.Entries[1].Sheet == 2 &&
           cellBack.Entries[1].TextValue == "=SUM(A1:A2)" &&
           cellBack.Entries[2].Kind ==
               SheetCellEntry.NumberKind &&
           cellBack.Entries[2].RealValue == 42.5,
        "sheet-cell blob round-trips sheets/names/cells");
    Assert(OleObjectBlob.UnwrapSheetCells(blob) is null &&
           OleObjectBlob.UnwrapVendorState(cellBlob) is null &&
           OleObjectBlob.UnwrapSheetCells(cellBlob[..^3])
               is null,
        "cell/vendor tags do not cross-read; truncated " +
        "cell blob rejected, not thrown");
});

Check("activex: vendor discovery generalization", () =>
{
    // 2026-12-16: after TTF160's ByRef pFileType rejection,
    // the incidental-rejection shapes are generalized in
    // one pass so the next OCX does not lose internal-edit
    // state the same way. Each fixture below was rejected
    // or mis-picked before.
    AxCoClass Pair(string name, AxMethod save, AxMethod load) =>
        new(name, Guid.NewGuid(), Methods: new[] { save, load });
    AxParameter P(string name, AxVarType kind,
        bool byRef = false, bool optional = false,
        object? def = null, bool paramArray = false,
        AxType? element = null) =>
        new(name,
            new AxType(kind, ByRef: byRef,
                IsArray: element is not null || paramArray,
                ElementType: element),
            Optional: optional, DefaultValue: def,
            HasDefault: def is not null,
            IsParamArray: paramArray);

    // SheetName before FileName: the file/path-named
    // parameter wins, SheetName is filled "".
    var sheetFirst = VendorStateDiscovery.Discover(Pair(
        "SheetFirst",
        new AxMethod("SaveToFile", 1, AxType.Boolean, new[]
        {
            P("SheetName", AxVarType.String),
            P("FileName", AxVarType.String),
        }),
        new AxMethod("LoadFromFile", 2, AxType.Boolean, new[]
        {
            P("SheetName", AxVarType.String),
            P("FileName", AxVarType.String),
        })));
    Assert(sheetFirst.Count == 1 &&
           sheetFirst[0].SaveAttempts[0][0].Kind ==
               VendorArg.TextKind &&
           sheetFirst[0].SaveAttempts[0][1].Kind ==
               VendorArg.FilePathKind &&
           sheetFirst[0].LoadAttempts[0][1].Kind ==
               VendorArg.FilePathKind,
        "FileName preferred over earlier SheetName");

    // "Profile" contains "file" but is not a filename.
    var profile = VendorStateDiscovery.Discover(Pair(
        "Profile",
        new AxMethod("SaveToFile", 1, AxType.Boolean, new[]
        {
            P("Profile", AxVarType.String),
            P("FileName", AxVarType.String),
        }),
        new AxMethod("LoadFromFile", 2, AxType.Boolean, new[]
        {
            P("FileName", AxVarType.String),
        })));
    Assert(profile.Count == 1 &&
           profile[0].SaveAttempts[0][1].Kind ==
               VendorArg.FilePathKind,
        "Profile string is not mistaken for the filename");

    // Lone string parameter, unnamed and not first, is the
    // filename; FileType guesses still vary.
    var loneString = VendorStateDiscovery.Discover(Pair(
        "LoneString",
        new AxMethod("Write", 1, AxType.Long, new[]
        {
            P("Mode", AxVarType.Short),
            P("Target", AxVarType.String),
        }),
        new AxMethod("Read", 2, AxType.Long, new[]
        {
            P("Target", AxVarType.String),
        })));
    Assert(loneString.Count == 1 &&
           loneString[0].SaveAttempts[0][0].IntValue == 0 &&
           loneString[0].SaveAttempts[0][1].Kind ==
               VendorArg.FilePathKind &&
           loneString[0].LoadAttempts[0][0].Kind ==
               VendorArg.FilePathKind,
        "lone unnamed string parameter is the filename");

    // Variant filename (new SaveData/LoadData pair): hint
    // VT_VARIANT, ByRef load filename VT_BYREF|VT_VARIANT,
    // and both survive the blob round-trip.
    var variantFile = VendorStateDiscovery.Discover(Pair(
        "VariantFile",
        new AxMethod("SaveData", 1, AxType.Boolean, new[]
        {
            P("FileName", AxVarType.Variant),
            P("Mode", AxVarType.Long),
        }),
        new AxMethod("LoadData", 2, AxType.Boolean, new[]
        {
            P("pFileName", AxVarType.Variant, byRef: true),
        })));
    Assert(variantFile.Count == 1 &&
           variantFile[0].SaveAttempts[0][0].Kind ==
               VendorArg.FilePathKind &&
           variantFile[0].SaveAttempts[0][0].DispatchHint ==
               12 &&
           variantFile[0].LoadAttempts[0][0].ByRef &&
           variantFile[0].LoadAttempts[0][0].DispatchHint ==
               (12 | 0x4000),
        "Variant filename accepted with VT_VARIANT hint");
    var variantBack = OleObjectBlob.UnwrapVendorState(
        OleObjectBlob.WrapVendorState(new VendorStateBlob(
            "SaveData", "LoadData", "state",
            variantFile[0].LoadAttempts,
            new byte[] { 9 })))!;
    Assert(variantBack.LoadAttempts[0][0].DispatchHint ==
               (12 | 0x4000),
        "Variant filename hint round-trips through blob");

    // String/Variant returns are ignored; object/array
    // returns still reject.
    var stringReturn = VendorStateDiscovery.Discover(Pair(
        "StringReturn",
        new AxMethod("Write", 1, AxType.String, new[]
            { P("FileName", AxVarType.String) }),
        new AxMethod("Read", 2, AxType.Variant, new[]
            { P("FileName", AxVarType.String) })));
    Assert(stringReturn.Count == 1,
        "String/Variant save-load returns accepted");
    var objectReturn = VendorStateDiscovery.Discover(Pair(
        "ObjectReturn",
        new AxMethod("Write", 1,
            new AxType(AxVarType.Dispatch), new[]
            { P("FileName", AxVarType.String) }),
        new AxMethod("Read", 2, AxType.Long, new[]
            { P("FileName", AxVarType.String) })),
        out var objectReturnNotes);
    Assert(objectReturn.Count == 0 &&
           objectReturnNotes.Any(n =>
               n.Contains("return type Dispatch")),
        "object return still rejected: " +
        string.Join(" | ", objectReturnNotes));

    // Overloads: unusable first Write (required object
    // parameter) must not hide the usable second one; its
    // DispId is the one captured.
    var overloads = new AxCoClass("Overloads",
        Guid.NewGuid(), Methods: new[]
        {
            new AxMethod("Write", 10, AxType.Long, new[]
            {
                P("FileName", AxVarType.String),
                P("Stream", AxVarType.Dispatch),
            }),
            new AxMethod("Write", 11, AxType.Long, new[]
            {
                P("FileName", AxVarType.String),
            }),
            new AxMethod("Read", 12, AxType.Long, new[]
            {
                P("FileName", AxVarType.String),
            }),
        });
    var overloadFound = VendorStateDiscovery.Discover(
        overloads, out var overloadNotes);
    Assert(overloadFound.Count == 1 &&
           overloadFound[0].SaveDispId == 11 &&
           overloadNotes.Any(n =>
               n.Contains("using overload 2 of 2")),
        "usable overload found past rejected first: " +
        string.Join(" | ", overloadNotes));

    // New exact pairs behind the established ones; bare
    // Save/Load deliberately held (generic subset-save
    // would preempt the property bag) but named in the
    // diagnostic so it can be added on evidence.
    foreach (var (saveName, loadName) in new[]
    {
        ("WriteFile", "ReadFile"),
        ("SaveFile", "OpenFile"),
        ("SaveState", "LoadState"),
        ("SaveState", "RestoreState"),
        ("SaveGrid", "LoadGrid"),
    })
    {
        var pairFound = VendorStateDiscovery.Discover(Pair(
            saveName,
            new AxMethod(saveName, 1, AxType.Boolean, new[]
                { P("FileName", AxVarType.String) }),
            new AxMethod(loadName, 2, AxType.Boolean, new[]
                { P("FileName", AxVarType.String) })));
        Assert(pairFound.Count == 1 &&
               pairFound[0].SaveMethod == saveName &&
               pairFound[0].LoadMethod == loadName,
            $"{saveName}/{loadName} pair discovered");
    }
    var bareSaveLoad = VendorStateDiscovery.Discover(Pair(
        "BareSaveLoad",
        new AxMethod("Save", 1, AxType.Boolean, new[]
            { P("FileName", AxVarType.String) }),
        new AxMethod("Load", 2, AxType.Boolean, new[]
            { P("FileName", AxVarType.String) })),
        out var bareNotes);
    Assert(bareSaveLoad.Count == 0 &&
           bareNotes.Any(n => n.Contains("Save") &&
                              n.Contains("Load")),
        "bare Save/Load held, named in diagnostic: " +
        string.Join(" | ", bareNotes));

    // Optional object/array/ParamArray parameters fill
    // Nothing/empty-array with a Missing alternate attempt
    // instead of rejecting the pair; the new arg kinds
    // round-trip through the blob.
    var optionalFills = VendorStateDiscovery.Discover(Pair(
        "OptionalFills",
        new AxMethod("SaveToFile", 1, AxType.Boolean, new[]
        {
            P("FileName", AxVarType.String),
            P("Options", AxVarType.Dispatch, optional: true),
            P("Blob", AxVarType.Byte, optional: true,
                element: new AxType(AxVarType.Byte)),
            P("Rest", AxVarType.Variant, paramArray: true,
                element: AxType.Variant),
        }),
        new AxMethod("LoadFromFile", 2, AxType.Boolean, new[]
        {
            P("FileName", AxVarType.String),
            P("Options", AxVarType.Dispatch, optional: true),
        })));
    Assert(optionalFills.Count == 1 &&
           optionalFills[0].SaveAttempts[0]
               .Select(a => a.Kind).SequenceEqual(new[]
               {
                   VendorArg.FilePathKind,
                   VendorArg.NothingKind,
                   VendorArg.EmptyArrayKind,
                   VendorArg.EmptyArrayKind,
               }) &&
           optionalFills[0].SaveAttempts[0][1].DispatchHint ==
               9 &&
           optionalFills[0].SaveAttempts[0][2].DispatchHint ==
               (0x2000 | 17) &&
           optionalFills[0].SaveAttempts[0][3].DispatchHint ==
               (0x2000 | 12) &&
           optionalFills[0].SaveAttempts.Skip(1).Any(a =>
               a.Any(arg => arg.Kind ==
                   VendorArg.MissingKind)),
        "optional object/array/ParamArray filled, " +
        "Missing alternate offered");
    var primary = optionalFills[0].SaveAttempts[0];
    Assert(primary[1].ToObject("x") is null &&
           primary[2].ToObject("x") is Array { Length: 0 } &&
           optionalFills[0].SaveAttempts
               .SelectMany(a => a)
               .First(a => a.Kind == VendorArg.MissingKind)
               .ToObject("x") ==
               System.Reflection.Missing.Value,
        "Nothing/empty-array/Missing marshal values");
    var fillsBack = OleObjectBlob.UnwrapVendorState(
        OleObjectBlob.WrapVendorState(new VendorStateBlob(
            "SaveToFile", "LoadFromFile", "state",
            optionalFills[0].LoadAttempts,
            new byte[] { 7 })))!;
    Assert(fillsBack.LoadAttempts[0][1].Kind ==
               VendorArg.NothingKind &&
           fillsBack.LoadAttempts[0][1].DispatchHint == 9,
        "Nothing fill round-trips through blob");

    // Required array still rejects (inventing it could
    // make a lossy save preempt the property bag).
    var requiredArray = VendorStateDiscovery.Discover(Pair(
        "RequiredArray",
        new AxMethod("SaveToFile", 1, AxType.Boolean, new[]
        {
            P("FileName", AxVarType.String),
            P("Data", AxVarType.Byte,
                element: new AxType(AxVarType.Byte)),
        }),
        new AxMethod("LoadFromFile", 2, AxType.Boolean, new[]
            { P("FileName", AxVarType.String) })),
        out var requiredArrayNotes);
    Assert(requiredArray.Count == 0 &&
           requiredArrayNotes.Any(n =>
               n.Contains("Data") && n.Contains("required")),
        "required array parameter still rejected: " +
        string.Join(" | ", requiredArrayNotes));

    // Date/Currency zero fills in their own VARTYPE, and
    // defaults whose CLR type mismatches the parameter
    // (DateTime default, Variant string default) no longer
    // fault discovery itself.
    var scalarShapes = VendorStateDiscovery.Discover(Pair(
        "ScalarShapes",
        new AxMethod("Write", 1, AxType.Long, new[]
        {
            P("FileName", AxVarType.String),
            P("When", AxVarType.Date),
            P("Amount", AxVarType.Currency),
            P("Stamp", AxVarType.Date, optional: true,
                def: new DateTime(2020, 1, 2)),
            P("Anything", AxVarType.Variant, optional: true,
                def: "x"),
        }),
        new AxMethod("Read", 2, AxType.Long, new[]
            { P("FileName", AxVarType.String) })));
    Assert(scalarShapes.Count == 1 &&
           scalarShapes[0].SaveAttempts[0][1].Kind ==
               VendorArg.RealKind &&
           scalarShapes[0].SaveAttempts[0][1].DispatchHint ==
               7 &&
           scalarShapes[0].SaveAttempts[0][2].DispatchHint ==
               6 &&
           scalarShapes[0].SaveAttempts[0][3].RealValue ==
               new DateTime(2020, 1, 2).ToOADate() &&
           scalarShapes[0].SaveAttempts[0][4].Kind ==
               VendorArg.TextKind &&
           scalarShapes[0].SaveAttempts[0][4].TextValue ==
               "x" &&
           scalarShapes[0].SaveAttempts[0][4].DispatchHint ==
               12,
        "Date/Currency fills and mismatched defaults safe");
});

Check("activex: vendor save crash blacklist (begin w/o done)", () =>
{
    // A vendor save attempt that kills the IDE natively leaves
    // a breadcrumb begin marker with no done; that exact
    // control+method+args must be skipped from then on, while
    // completed attempts and old-format lines never blacklist.
    const string f1Clsid =
        "{8C7E5A10-0000-4000-8000-000000000001}";
    string Begin(string control, string method, string args) =>
        "2026-12-16 15:00:00.000 pid=1 tid=1 " +
        "vendor-save-begin v1 " +
        OcxBreadcrumb.VendorSaveKey(control, method, args);
    string Done(string control, string method, string args) =>
        "2026-12-16 15:00:01.000 pid=1 tid=1 " +
        "vendor-save-done v1 " +
        OcxBreadcrumb.VendorSaveKey(control, method, args);
    var crashedKey = OcxBreadcrumb.VendorSaveKey(
        f1Clsid, "Write", "<file.htm>, 5");

    // Begin without done = crashed = skipped.
    Assert(OcxBreadcrumb.UnmatchedVendorSaveBegins(new[]
        {
            Begin(f1Clsid, "Write", "<file.htm>, 5"),
        }).Contains(crashedKey),
        "begin without done blacklists the attempt");
    // Begin + done = survived = not skipped.
    Assert(!OcxBreadcrumb.UnmatchedVendorSaveBegins(new[]
        {
            Begin(f1Clsid, "Write", "<file.htm>, 5"),
            Done(f1Clsid, "Write", "<file.htm>, 5"),
        }).Contains(crashedKey),
        "begin+done does not blacklist");
    // Crashed on the second run still blacklists (counting,
    // not mere presence of a done somewhere).
    Assert(OcxBreadcrumb.UnmatchedVendorSaveBegins(new[]
        {
            Begin(f1Clsid, "Write", "<file.htm>, 5"),
            Done(f1Clsid, "Write", "<file.htm>, 5"),
            Begin(f1Clsid, "Write", "<file.htm>, 5"),
        }).Contains(crashedKey),
        "begin+done+begin blacklists (second run died)");
    // Old-format Crumb lines are ignored even with no done:
    // they predate done markers and cover months of successes.
    Assert(OcxBreadcrumb.UnmatchedVendorSaveBegins(new[]
        {
            "2026-12-16 15:00:00.000 pid=1 tid=1 " +
            "TTF160.F1Book: vendor Write(<file.htm>, 5)",
            "2026-12-16 15:00:00.000 pid=1 tid=1 " +
            "TTF160.F1Book: vendor Write(<file.xls>, 1)",
        }).Count == 0,
        "old-format vendor lines never blacklist");
    // A different control, method or args is a different
    // attempt and is not skipped.
    var onlyCrashed = OcxBreadcrumb.UnmatchedVendorSaveBegins(
        new[] { Begin(f1Clsid, "Write", "<file.htm>, 5") });
    Assert(!onlyCrashed.Contains(OcxBreadcrumb.VendorSaveKey(
               "{8C7E5A10-0000-4000-8000-000000000002}",
               "Write", "<file.htm>, 5")) &&
           !onlyCrashed.Contains(OcxBreadcrumb.VendorSaveKey(
               f1Clsid, "SaveToFile", "<file.htm>, 5")) &&
           !onlyCrashed.Contains(OcxBreadcrumb.VendorSaveKey(
               f1Clsid, "Write", "<file.xls>, 1")),
        "different control/method/args not skipped");
    // CLSID spelling does not matter: braces/case variants of
    // the same control share one key.
    Assert(OcxBreadcrumb.VendorSaveKey(
               f1Clsid.ToLowerInvariant(), "Write",
               "<file.htm>, 5") == crashedKey &&
           OcxBreadcrumb.VendorSaveKey(
               "8c7e5a10-0000-4000-8000-000000000001",
               "Write", "<file.htm>, 5") == crashedKey,
        "CLSID spelling normalized in the key");
    // Done with no begin (begin truncated away) matches
    // nothing; garbage lines are inert.
    Assert(OcxBreadcrumb.UnmatchedVendorSaveBegins(new[]
        {
            Done(f1Clsid, "Write", "<file.htm>, 5"),
            "(breadcrumb log truncated at 4 MB)",
            "",
        }).Count == 0,
        "orphan done / garbage lines blacklist nothing");

    // End to end through the real log file (env override):
    // Mark begin, no done -> scan reports the attempt; Mark
    // done -> scan clears it; missing file -> empty, no throw.
    var crumbPath = Path.Combine(Path.GetTempPath(),
        "musevb-vendor-blacklist-check-" +
        Guid.NewGuid().ToString("N") + ".log");
    var previous = Environment.GetEnvironmentVariable(
        "MuseVB_OCX_BREADCRUMB");
    try
    {
        Environment.SetEnvironmentVariable(
            "MuseVB_OCX_BREADCRUMB", crumbPath);
        Assert(OcxBreadcrumb.CrashedVendorSaveAttempts()
                   .Count == 0,
            "missing breadcrumb log scans empty");
        OcxBreadcrumb.MarkVendorSaveBegin(
            f1Clsid, "Write", "<file.htm>, 5");
        Assert(OcxBreadcrumb.CrashedVendorSaveAttempts()
                   .Contains(crashedKey),
            "unmatched begin in log file is reported");
        OcxBreadcrumb.MarkVendorSaveDone(
            f1Clsid, "Write", "<file.htm>, 5");
        Assert(!OcxBreadcrumb.CrashedVendorSaveAttempts()
                    .Contains(crashedKey),
            "done in log file clears the attempt");
    }
    finally
    {
        Environment.SetEnvironmentVariable(
            "MuseVB_OCX_BREADCRUMB", previous);
        try { File.Delete(crumbPath); } catch { }
    }
});


Check("activex: VB6 chunked $ string + binary .frx properties", () =>
{
    // 2026-12-17 calendar project: F1Book state is _0.._35
    // $"Form1.frx":offset string chunks + _count/_ver, fpSpread
    // state is binary SpreadDesigner. Both were dropped, so
    // VB6 forms opened with initialized controls.
    var dir = Directory.CreateDirectory(Path.Combine(
        Path.GetTempPath(), "musevb-ocx-" + Guid.NewGuid().ToString("N")));
    try
    {
        var frm = FlexGridFrm.Replace("Rows = 5",
            "_0 = $\"Form1.frx\":0000\n" +
            "          _1 = $\"Form1.frx\":000B\n" +
            "          _count = 2\n" +
            "          _ver = 2\n" +
            "          SpreadDesigner = \"Form1.frx\":0016\n" +
            "          Rows = 5");
        var doc = FrmParser.Parse(frm);
        var grid = doc.FindControl("grid")!;
        Assert(grid.GetProperty("_0")!.Value is
            FrmValue.FrxReference { IsString: true },
            "$ frx reference parses as string property");
        Assert(FrmSerializer.Serialize(doc).Contains(
            "$\"Form1.frx\":0000"),
            "$ preserved on save");
        byte[] Entry(byte[] payload) =>
            BitConverter.GetBytes(payload.Length).Concat(payload)
                .ToArray();
        var frx = Entry("chunk-A"u8.ToArray())
            .Concat(Entry("chunk-B"u8.ToArray()))
            .Concat(Entry(new byte[] { 9, 8, 7 })).ToArray();
        var frmPath = Path.Combine(dir.FullName, "Form1.frm");
        File.WriteAllText(frmPath, frm);
        File.WriteAllBytes(Path.Combine(dir.FullName, "Form1.frx"),
            frx);
        var result = VbCompiler.CompileProject(
            new[] { new ModuleInput(frm, "Form1", ModuleKind.Form,
                frmPath) },
            "ChunkApp",
            new CompileOptions(WinForms: true, StartupForm: "Form1",
                ActiveXTypeLibraries: new[]
                {
                    FlexGridLibrary(AxBitness.X86),
                }));
        var cs = result.GeneratedCSharp;
        // Chunks/_count/_ver/SpreadDesigner are property-bag
        // entries, not dispatch members (2026-12-17 calendar
        // log: "has no member '_0'", SpreadDesigner
        // DISP_E_TYPEMISMATCH): one LoadPersistedPropertyBag
        // call serving the whole .frm property set.
        Assert(cs.Contains("LoadPersistedPropertyBag(") &&
            cs.Contains("\"_0\"") && cs.Contains("\"chunk-A\"") &&
            cs.Contains("\"_1\"") && cs.Contains("\"chunk-B\"") &&
            cs.Contains("\"_count\"") &&
            cs.Contains("\"_ver\"") &&
            !cs.Contains("TrySetPersistedMember(\"_0\""),
            "chunks + _count/_ver emitted as property bag");
        Assert(cs.IndexOf("\"_0\"", StringComparison.Ordinal) <
            cs.IndexOf("\"_count\"", StringComparison.Ordinal),
            "chunks before _count in bag entries");
        Assert(cs.Contains("\"SpreadDesigner\"") &&
            cs.Contains(Convert.ToBase64String(
                new byte[] { 9, 8, 7 })),
            "binary SpreadDesigner payload in property bag");
    }
    finally { dir.Delete(recursive: true); }
});

Check("activex: calendar frm shape + rebuild _count guard", () =>
{
    // Actual 2021 calendar project shape (2026-12-17 retest:
    // still initialized, log "live host preserved, stored blob
    // none", no chunk lines): TTF160Ctl.F1Book with _ExtentX/Y
    // BEFORE _0.. chunks at real offsets, _count/_ver after;
    // FPSpreadADO.fpSpread with _Version/_StockProps/Font block
    // before binary SpreadDesigner.
    var frm = """
        VERSION 5.00
        Object = "{B0475000-7740-11D1-BDC3-0020AF9F8E6E}#6.1#0"; "TTF16.OCX"
        Object = "{F856EC8B-F03C-4515-BDC6-64CBD617566A}#6.0#0"; "fpSpr60.ocx"
        Begin VB.Form Form1
           Caption = "Calendar"
           ClientHeight = 6000
           ClientWidth = 9000
           Begin TTF160Ctl.F1Book F1Book1
              Height = 11055
              Left = 0
              TabIndex = 1
              Top = 1800
              Width = 20175
              _ExtentX = 35586
              _ExtentY = 19500
              _0 = $"Form1.frx":0000
              _1 = $"Form1.frx":0409
              _count = 36
              _ver = 2
           End
           Begin FPSpreadADO.fpSpread Ssheet1
              Height = 4935
              Left = 360
              TabIndex = 15
              Top = 1560
              Width = 9735
              _Version = 393216
              _ExtentX = 17171
              _ExtentY = 8705
              _StockProps = 64
              BeginProperty Font {0BE35203-8F91-11CE-9DE3-00AA004BB851}
                 Name = "MS Sans Serif"
                 Size = 8.25
              EndProperty
              SpreadDesigner = "Form1.frx":23F72
           End
        End
        Option Explicit
        """;
    var doc = FrmParser.Parse(frm);
    var book = doc.FindControl("F1Book1")!;
    var names = book.Properties.Select(p => p.Name).ToList();
    Assert(names.IndexOf("_0") > names.IndexOf("_ExtentY") &&
           names.IndexOf("_count") > names.IndexOf("_1") &&
           names.IndexOf("_ver") > names.IndexOf("_count"),
        "calendar property order preserved");
    Assert(book.GetProperty("_0")!.Value is
        FrmValue.FrxReference { IsString: true, Offset: "0000" } &&
        book.GetProperty("_1")!.Value is
        FrmValue.FrxReference { IsString: true, Offset: "0409" },
        "actual $ chunk offsets parse as string refs");
    var sheet = doc.FindControl("Ssheet1")!;
    Assert(sheet.GetProperty("SpreadDesigner")!.Value is
        FrmValue.FrxReference { IsString: false, Offset: "23F72" },
        "SpreadDesigner parses as binary ref");
    // Designer rebuild guard (source scan: DesignCanvas is
    // WinForms, not headless-runnable): _count/_ver must only
    // be put in the pass that applied the chunks, and the
    // stored-state fingerprint must cover chunk/SpreadDesigner
    // state, not OleObjectBlob alone.
    var canvas = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "src", "MuseVB.Designer.UI", "DesignCanvas.cs"));
    Assert(canvas.Contains("CollectPersistedBagEntries") &&
           canvas.Contains("host.LoadPersistedPropertyBag("),
        "designer loads chunk/binary state via property bag");
    Assert(!canvas.Contains("chunked $ string state applied") &&
           !canvas.Contains("binary .frx property applied"),
        "no misleading applied log before Load result");
    Assert(canvas.Contains(
        "foreach (var property in control.Properties)\n" +
        "        {\n" +
        "            if (property.Value is FrmValue.FrxReference)"),
        "fingerprint covers all .frx state");
    Assert(canvas.Contains("StoredBlobFingerprintShort(control)"),
        "rebuild log uses short fingerprint");
    // Initial-apply timing (2026-12-17 retest 2: no chunk
    // log at open, still initialized): constructor Rebuild
    // queues chunks, EndInitOcx flushes pre-handle, handle
    // creation re-initializes over them. Host must record
    // persisted members flushed pre-handle and replay them
    // once from OnHandleCreated; DocumentView must buffer
    // canvas diagnostics until MainForm subscribes (the
    // canvas replay otherwise dies in the view).
    var host = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "src", "MuseVB.WinForms", "VbAxHost.cs"));
    Assert(host.Contains("_persistedPreHandle") &&
           host.Contains("Persisted: true") &&
           host.Contains("replaying {replay.Count} persisted"),
        "persisted members replay after handle creation");
    // Property-bag load (2026-12-17 calendar retest 3):
    // _0.._35 are not dispatch members and SpreadDesigner
    // dispatch put type-mismatched; VB6 loads both via
    // IPersistPropertyBag::Load. The interface IID was also
    // wrong (2240B3B0...), so QI always missed.
    Assert(host.Contains(
               "37D84F60-42CB-11CE-8135-00AA004BB851") &&
           host.Contains("LoadPersistedPropertyBagNow") &&
           host.Contains("ServingPropertyBag") &&
           host.Contains("persisted state NOT applied"),
        "property-bag Load with correct IID, honest log");
    // Heap corruption 0xc0000374 opening the calendar
    // project after the bag-Load change (2026-12-17):
    // IPropertyBag.Read is [in,out] with only pVar->vt
    // valid on entry, so `ref object` VARIANT marshaling
    // converts/VariantClears a garbage payload pointer.
    // The VARIANT parameters must stay bare IntPtr with
    // manual fill/copy, wrong-typed values must answer
    // DISP_E_TYPEMISMATCH instead of a bogus pointer, and
    // an unreconstructable object payload (SpreadDesigner
    // GUID F6F07540..., REGDB_E_CLASSNOTREG) must never
    // be served as a SAFEARRAY where an object was asked.
    Assert(host.Contains("IntPtr value,") &&
           !host.Contains("ref object? value") &&
           host.Contains("FillBagVariant") &&
           host.Contains("ReadBagVariant") &&
           host.Contains("UnreconstructedBagObject") &&
           host.Contains("IErrorLog? errorLog") &&
           host.Contains("IPersistPropertyBag.Load returned"),
        "property bag VARIANTs are manual IntPtr, no " +
        "ref-object marshaling of vt-only variants");
    var view = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..",
        "src", "MuseVB.IDE", "DocumentView.cs"));
    Assert(view.Contains("_diagnosticReplay") &&
           view.Contains("OnCanvasDiagnostic"),
        "document view buffers diagnostics until shell " +
        "subscribes");
});

Check("activex: .frx OleObjectBlob + bag compile into form", () =>
{
    var dir = Directory.CreateDirectory(Path.Combine(
        Path.GetTempPath(), "musevb-ocx-" + Guid.NewGuid().ToString("N")));
    try
    {
        var frm = FlexGridFrm.Replace("Rows = 5",
            "OleObjectBlob = \"Form1.frx\":0000\n          Rows = 5");
        var frmPath = Path.Combine(dir.FullName, "Form1.frm");
        File.WriteAllText(frmPath, frm);
        // Opaque VB6-style blob at offset 0.
        File.WriteAllBytes(Path.Combine(dir.FullName, "Form1.frx"),
            new byte[] { 1, 2, 3, 4, 5 });
        var result = VbCompiler.CompileProject(
            new[] { new ModuleInput(frm, "Form1", ModuleKind.Form,
                frmPath) },
            "FrxApp",
            new CompileOptions(WinForms: true, StartupForm: "Form1",
                ActiveXTypeLibraries: new[]
                {
                    FlexGridLibrary(AxBitness.X86),
                }));
        Assert(result.GeneratedCSharp.Contains("grid.LoadOcxBlob("),
            "opaque OleObjectBlob loads into the control");
        Assert(result.GeneratedCSharp.Contains(
                   Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5 })),
            "blob bytes embedded");

        // MuseVB property bag blob -> typed assignments.
        var bag = new FrxPropertyBag();
        bag.Set("Rows", FrxValue.OfLong(9));
        File.WriteAllBytes(Path.Combine(dir.FullName, "Form1.frx"),
            bag.ToBytes());
        var bagResult = VbCompiler.CompileProject(
            new[] { new ModuleInput(frm, "Form1", ModuleKind.Form,
                frmPath) },
            "FrxBagApp",
            new CompileOptions(WinForms: true, StartupForm: "Form1",
                ActiveXTypeLibraries: new[]
                {
                    FlexGridLibrary(AxBitness.X86),
                }));
        Assert(bagResult.GeneratedCSharp.Contains(
                   "grid.Rows = 9; // .frx property bag"),
            "bag entries assign through the facade");
    }
    finally
    {
        dir.Delete(recursive: true);
    }
});

Check("headless mode still compiles the synthetic form", () =>
{
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(SyntheticFrm, "frmSynthetic", ModuleKind.Form) },
        "SyntheticHeadless");
    Assert(result.GeneratedCSharp.Contains("MuseVB.VBControl[] cmdDigit"),
        "headless control array field");
});

// ---- 4. apphost ---------------------------------------------------------
Check("apphost embeds dll name + GUI subsystem", () =>
{
    var exe = VbCompiler.CreateAppHost("Calculator.dll");
    var text = System.Text.Encoding.UTF8.GetString(exe);
    Assert(text.Contains("Calculator.dll\0"), "dll name embedded");
    var peOffset = BitConverter.ToInt32(exe, 0x3C);
    var subsystem = BitConverter.ToUInt16(exe, peOffset + 4 + 20 + 68);
    Assert(subsystem == 2, $"GUI subsystem (got {subsystem})");
    Console.WriteLine($"     apphost {exe.Length:N0} bytes");
    var runtime = new FileInfo(typeof(MuseVB.VB).Assembly.Location).Length;
    var winForms = new FileInfo(VbCompiler.FindWinFormsAssembly()!).Length;
    Console.WriteLine($"     MuseVB.Runtime.dll {runtime:N0} bytes, " +
                      $"MuseVB.WinForms.dll {winForms:N0} bytes");
});


// ---- 6. full-feature reference controls (2026-12-13) -------------------
// User directive: no feature limiting. Enum-typed property with
// named values, typelib constants in code (bare + qualified),
// hidden member, optional-no-default (IsMissing), non-control
// coclass via Dim As New Lib.Class, unknown .frm property applied
// late-bound instead of a not-mapped comment.

Check("full-feature: OCX enum/constants/hidden/com-class/late-bound", () =>
{
    var library = new AxTypeLibrary(
        "SpreadLib", Guid.NewGuid(), "8.0", "SPR32X80.OCX",
        AxBitness.X86,
        CoClasses: new[]
        {
            new AxCoClass("fpSpread", Guid.NewGuid(),
                ProgId: "SpreadLib.fpSpread",
                Properties: new[]
                {
                    new AxProperty("MaxCols", 1, AxType.Long),
                    new AxProperty("MaxRows", 2, AxType.Long),
                    new AxProperty("Col", 3, AxType.Long),
                    new AxProperty("Row", 4, AxType.Long),
                    new AxProperty("Text", 5, AxType.String),
                    new AxProperty("ScrollBars", 6,
                        new AxType(AxVarType.Long,
                            EnumName: "ScrollBarsSettings")),
                    new AxProperty("SecretMode", 7, AxType.Long,
                        Hidden: true),
                },
                Methods: new[]
                {
                    new AxMethod("SetText", 8, AxType.Void, new[]
                    {
                        new AxParameter("Col", AxType.Long),
                        new AxParameter("Row", AxType.Long),
                        new AxParameter("Value", AxType.Variant,
                            Optional: true),
                    }),
                },
                Events: new[]
                {
                    new AxEvent("LeaveCell", 9, new[]
                    {
                        new AxParameter("Col", AxType.Long),
                        new AxParameter("Row", AxType.Long),
                        new AxParameter("NewCol", AxType.Long),
                        new AxParameter("NewRow", AxType.Long),
                        new AxParameter("Cancel",
                            new AxType(AxVarType.Boolean,
                                ByRef: true)),
                    }),
                }),
            new AxCoClass("SpreadHelper", Guid.NewGuid(),
                IsControl: false,
                Methods: new[]
                {
                    new AxMethod("Compute", 1, AxType.Long, new[]
                    {
                        new AxParameter("Value", AxType.Long),
                    }),
                }),
        },
        Enums: new[]
        {
            new AxEnum("ScrollBarsSettings", new[]
            {
                new AxEnumMember("ScrollBarsNone", 0),
                new AxEnumMember("ScrollBarsHorizontal", 1),
                new AxEnumMember("ScrollBarsVertical", 2),
                new AxEnumMember("ScrollBarsBoth", 3),
            }),
        },
        Modules: new[]
        {
            new AxModule("SpreadConstants", new[]
            {
                new AxConstant("SpreadMaxCols", 32767),
            }),
        });
    const string frm = """
        VERSION 5.00
        Begin VB.Form Form1
           Caption = "Spread"
           ClientHeight = 4000
           ClientWidth = 6000
           Begin SpreadLib.fpSpread spr
              Height = 2000
              Left = 120
              Top = 120
              Width = 4000
              TabIndex = 3
              Visible = -1
              Tag = "grid"
              MaxCols = 10
              ScrollBars = 3
              FutureProperty = 42
           End
        End
        Option Explicit
        Private Sub Form_Load()
            spr.Col = 1
            spr.Row = 1
            spr.Text = "hello"
            spr.SecretMode = 1
            spr.SetText 1, 1
            spr.Height = 2400
            spr.Width = spr.Width + 120
            spr.Visible = False
            Debug.Print spr.Height
            Debug.Print SpreadMaxCols
            Debug.Print ScrollBarsBoth
            Debug.Print SpreadLib.ScrollBarsVertical
            Dim helper As New SpreadLib.SpreadHelper
            Debug.Print helper.Compute(21)
        End Sub
        Private Sub spr_LeaveCell(Col As Long, Row As Long, NewCol As Long, NewRow As Long, Cancel As Boolean)
            Cancel = False
        End Sub
        """;
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(frm, "Form1", ModuleKind.Form) },
        "SpreadApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[] { library }));
    var cs = result.GeneratedCSharp;
    foreach (var text in new[]
    {
        "enum ScrollBarsSettings",
        "ScrollBarsBoth = 3",
        "spr.MaxCols = 10;",
        "ScrollBarsSettings.ScrollBarsBoth",
        // Extender .frm properties go to the host (twips), never
        // dispatched; unknown ones are log-and-skip TrySetMember.
        "spr.Height = 2000;",
        "spr.Width = 4000;",
        "spr.TabIndex = 3;",
        "spr.Visible = true;",
        "spr.Tag = \"grid\";",
        "spr.TrySetMember(\"FutureProperty\", 42)",
        // Code access to extender members uses host bounds.
        "spr.Height =",
        "SecretMode",
        "Constants.SpreadMaxCols",
        "Constants.ScrollBarsBoth",
        "new MuseVB.ActiveX.Generated.SpreadHelper()",
        "helper.Compute(",
        "spr.LeaveCell +=",
    })
        Assert(cs.Contains(text),
            $"generated C# should contain: {text}");
    Assert(!cs.Contains("(not mapped)"),
        "no not-mapped comments for reference control members");
    Assert(cs.Split("spr.Height =").Length >= 3,
        ".frm Height and code spr.Height both assign host bounds");
    Assert(!cs.Contains("SetMember(\"Height\"") &&
           !cs.Contains("TrySetMember(\"Height\"") &&
           !cs.Contains("SetOcxProperty(\"Height\""),
        "Height is never dispatched to the OCX");
});


// ---- 7. early-bound interop generation (AxImp pattern) -----------------
// Fixture shaped like a grid OCX: enum-heavy, indexed, write-only,
// keyword-named (volatile), ByRef/optional (Missing + typed
// defaults), SAFEARRAY, Currency/Date, Font/Picture dispatch slots,
// putref, hidden, extender + plumbing members that must be skipped,
// and events with ByRef Cancel. COM cannot run headless; the
// contract is verified by generated-source assertions + Roslyn
// compiling facade+types+interop+usage together.

static AxTypeLibrary InteropLibrary() => new(
    "InteropLib",
    Guid.Parse("{11111111-2222-3333-4444-555555555555}"),
    "8.0", "INTEROP.OCX", AxBitness.X86,
    CoClasses: new[]
    {
        new AxCoClass("Spread",
            Guid.Parse("{AAAAAAAA-0000-0000-0000-000000000001}"),
            ProgId: "InteropLib.Spread",
            DefaultInterface: "_DSpread",
            EventInterface: "_DSpreadEvents",
            EventInterfaceId:
                Guid.Parse("{BBBBBBBB-0000-0000-0000-000000000002}"),
            Properties: new[]
            {
                new AxProperty("Caption", -518, AxType.String),
                new AxProperty("Rows", 13, AxType.Long),
                new AxProperty("ScrollBars", 47,
                    new AxType(AxVarType.Long,
                        "ScrollBarsSettings",
                        EnumName: "ScrollBarsSettings")),
                new AxProperty("TextMatrix", 31, AxType.String,
                    IndexParameters: new[]
                    {
                        new AxParameter("Row", AxType.Long),
                        new AxParameter("Col", AxType.Long,
                            Optional: true, DefaultValue: 1,
                            HasDefault: true),
                    }),
                new AxProperty("CellValue", 32, AxType.Variant,
                    CanPut: true, CanPutRef: true,
                    IndexParameters: new[]
                    {
                        new AxParameter("Index", AxType.Long),
                    }),
                new AxProperty("WriteOnlySecret", 33, AxType.Long,
                    CanGet: false),
                new AxProperty("ReadOnlyInfo", 34, AxType.String,
                    CanPut: false),
                new AxProperty("volatile", 35, AxType.Long),
                new AxProperty("Font", -512,
                    new AxType(AxVarType.Dispatch, "IFontDisp"),
                    CanPut: false, CanPutRef: true),
                new AxProperty("Picture", -513,
                    new AxType(AxVarType.Dispatch, "IPictureDisp"),
                    CanPut: true, CanPutRef: true),
                // Extender members: never in the interop contract.
                new AxProperty("BackColor", -501,
                    new AxType(AxVarType.UInt32, "OLE_COLOR")),
                new AxProperty("Height", -1, AxType.Long),
                new AxProperty("Names", 64,
                    new AxType(AxVarType.String, IsArray: true,
                        ElementType: AxType.String)),
                new AxProperty("Scores", 65,
                    new AxType(AxVarType.Long, IsArray: true,
                        ElementType: AxType.Long)),
                new AxProperty("Price", 66,
                    new AxType(AxVarType.Currency)),
                new AxProperty("When", 67,
                    new AxType(AxVarType.Date)),
                new AxProperty("Ratio", 68,
                    new AxType(AxVarType.Single)),
                new AxProperty("SmallCount", 69,
                    new AxType(AxVarType.Short)),
                new AxProperty("BigCount", 70,
                    new AxType(AxVarType.Int64)),
                new AxProperty("ColorValue", 71,
                    new AxType(AxVarType.UInt32, "OLE_COLOR")),
                new AxProperty("Helper", 73,
                    new AxType(AxVarType.Dispatch, "SpreadHelper"),
                    CanPut: true, CanPutRef: true),
                new AxProperty("SecretMode", 74, AxType.Long,
                    Hidden: true),
            },
            Methods: new[]
            {
                new AxMethod("AddItem", 30, AxType.Void, new[]
                {
                    new AxParameter("Item", AxType.String),
                    new AxParameter("Index", AxType.Variant,
                        Optional: true),
                }),
                // Duplicate signature, different DispId: first wins.
                new AxMethod("AddItem", 99, AxType.Void, new[]
                {
                    new AxParameter("Item", AxType.String),
                    new AxParameter("Index", AxType.Variant,
                        Optional: true),
                }),
                new AxMethod("Configure", 71, AxType.Void, new[]
                {
                    // Date default is not a C# constant: Missing
                    // semantics. Typed defaults follow it.
                    new AxParameter("When",
                        new AxType(AxVarType.Date),
                        Optional: true,
                        DefaultValue: new DateTime(2020, 1, 2),
                        HasDefault: true),
                    new AxParameter("Mode",
                        new AxType(AxVarType.Long,
                            "ScrollBarsSettings",
                            EnumName: "ScrollBarsSettings"),
                        Optional: true, DefaultValue: 3,
                        HasDefault: true),
                    new AxParameter("Caption", AxType.String,
                        Optional: true, DefaultValue: "hi",
                        HasDefault: true),
                    new AxParameter("Price",
                        new AxType(AxVarType.Currency),
                        Optional: true, DefaultValue: 1.5m,
                        HasDefault: true),
                    new AxParameter("Enabled", AxType.Boolean,
                        Optional: true, DefaultValue: true,
                        HasDefault: true),
                }),
                new AxMethod("SetText", 8, AxType.Boolean, new[]
                {
                    new AxParameter("Col", AxType.Long),
                    new AxParameter("Row",
                        new AxType(AxVarType.Long, ByRef: true)),
                    new AxParameter("Value",
                        new AxType(AxVarType.Variant, ByRef: true)),
                }),
                new AxMethod("LoadData", 70, AxType.Boolean, new[]
                {
                    new AxParameter("Names",
                        new AxType(AxVarType.String, IsArray: true,
                            ElementType: AxType.String)),
                    new AxParameter("Scores",
                        new AxType(AxVarType.Long, ByRef: true,
                            IsArray: true,
                            ElementType: AxType.Long)),
                    new AxParameter("Mode",
                        new AxType(AxVarType.Long,
                            "ScrollBarsSettings",
                            EnumName: "ScrollBarsSettings"),
                        Optional: true, DefaultValue: 3,
                        HasDefault: true),
                }),
                new AxMethod("SumAll", 72,
                    new AxType(AxVarType.Double), new[]
                    {
                        new AxParameter("Values",
                            new AxType(AxVarType.Variant,
                                IsArray: true,
                                ElementType: AxType.Variant),
                            IsParamArray: true),
                    }),
                new AxMethod("Refresh", -550, AxType.Void),
                // Method sharing a property name: renamed, DispId
                // still drives dispatch.
                new AxMethod("Rows", 80, AxType.Void),
                // Plumbing: skipped.
                new AxMethod("_NewEnum", -4,
                    new AxType(AxVarType.Unknown), Hidden: true),
                new AxMethod("QueryInterface", 0x60000000,
                    AxType.Long),
            },
            Events: new[]
            {
                new AxEvent("Click", -600, IsDefault: true),
                new AxEvent("BeforeEdit", 80, new[]
                {
                    new AxParameter("Row", AxType.Long),
                    new AxParameter("Cancel",
                        new AxType(AxVarType.Boolean, ByRef: true)),
                    new AxParameter("Mode",
                        new AxType(AxVarType.Long, "EditMode",
                            EnumName: "EditMode")),
                }),
                new AxEvent("LeaveCell", 81, new[]
                {
                    new AxParameter("Col",
                        new AxType(AxVarType.Short)),
                    new AxParameter("Cancel",
                        new AxType(AxVarType.Short, ByRef: true)),
                    new AxParameter("NewValue",
                        new AxType(AxVarType.String, ByRef: true)),
                }),
                new AxEvent("DataLoaded", 82, new[]
                {
                    new AxParameter("Names",
                        new AxType(AxVarType.String, IsArray: true,
                            ElementType: AxType.String)),
                }),
            },
            DefaultInterfaceId:
                Guid.Parse("{AAAAAAAA-0000-0000-0000-00000000000A}")),
        new AxCoClass("SpreadHelper",
            Guid.Parse("{CCCCCCCC-0000-0000-0000-000000000003}"),
            ProgId: "InteropLib.SpreadHelper",
            DefaultInterface: "_DSpreadHelper",
            IsControl: false,
            Properties: new[]
            {
                new AxProperty("Title", 1, AxType.String),
                // Not a control: Height is a real member here.
                new AxProperty("Height", 2, AxType.Long),
            },
            Methods: new[]
            {
                new AxMethod("Compute", 3, AxType.Long, new[]
                {
                    new AxParameter("Value", AxType.Long),
                    new AxParameter("Scale", AxType.Long,
                        Optional: true),
                }),
            },
            DefaultInterfaceId:
                Guid.Parse("{CCCCCCCC-0000-0000-0000-00000000000C}")),
    },
    Enums: new[]
    {
        new AxEnum("ScrollBarsSettings", new[]
        {
            new AxEnumMember("flexNone", 0),
            new AxEnumMember("flexHorizontal", 1),
            new AxEnumMember("flexVertical", 2),
            new AxEnumMember("flexBoth", 3),
        }),
        new AxEnum("EditMode", new[]
        {
            new AxEnumMember("emNone", 0),
            new AxEnumMember("emEdit", 1),
        }),
    });

Check("interop: default+event interfaces, DispIds, MarshalAs", () =>
{
    var library = InteropLibrary();
    var spread = library.Classes[0];
    var interop = AxInteropGenerator.Generate(library, spread);
    Assert(interop == AxInteropGenerator.Generate(library, spread),
        "generation is deterministic");
    Assert(AxInteropGenerator.InterfaceNameFor(library, spread) ==
           "_DSpread" &&
           AxInteropGenerator.EventInterfaceNameFor(
               library, spread) == "_DSpreadEvents" &&
           AxInteropGenerator.FullInterfaceNameFor(
               library, spread) ==
               "MuseVB.ActiveX.Generated.InteropLib.Interop._DSpread",
        "interface names resolve through the generator");
    foreach (var text in new[]
    {
        "namespace MuseVB.ActiveX.Generated.InteropLib.Interop",
        "ComImport",
        "Guid(\"AAAAAAAA-0000-0000-0000-00000000000A\")",
        "Guid(\"BBBBBBBB-0000-0000-0000-000000000002\")",
        "ComInterfaceType.InterfaceIsIDispatch",
        "public interface _DSpread",
        "public interface _DSpreadEvents",
        // Stock Caption + BStr both directions.
        "DispId(-518)",
        "[return: System.Runtime.InteropServices.MarshalAs(" +
            "System.Runtime.InteropServices.UnmanagedType.BStr)]",
        "[param: System.Runtime.InteropServices.MarshalAs(" +
            "System.Runtime.InteropServices.UnmanagedType.BStr)]",
        // Enum-typed property uses the generated enum.
        "MuseVB.ActiveX.Generated.InteropLib.ScrollBarsSettings " +
            "ScrollBars",
        // Indexed: get_/set_, optional index default on the
        // getter only, put+putref indexed pair.
        "string get_TextMatrix(int row, int col = 1);",
        "void set_TextMatrix(int row, " +
            "[System.Runtime.InteropServices.Optional] int col, " +
            "[System.Runtime.InteropServices.MarshalAs(" +
            "System.Runtime.InteropServices.UnmanagedType.BStr)] " +
            "string value);",
        "object get_CellValue(int index);",
        "void set_CellValue(int index, ",
        "void set_CellValueRef(int index, ",
        // Write-only / read-only / keyword name.
        "int WriteOnlySecret { set; }",
        "string ReadOnlyInfo",
        "int @volatile { get; set; }",
        // Font putref-only setter; Picture put + putref method.
        "// Font: type-library type IFontDisp",
        "object Font",
        "void set_PictureRef(",
        "void set_HelperRef(",
        // SAFEARRAY typed arrays + sub-types.
        "string[] Names",
        "int[] Scores",
        "UnmanagedType.SafeArray, SafeArraySubType = " +
            "System.Runtime.InteropServices.VarEnum.VT_BSTR",
        "VarEnum.VT_I4",
        // Currency/Date/exact widths/OLE_COLOR.
        "decimal Price",
        "UnmanagedType.Currency",
        "System.DateTime When { get; set; }",
        "// When: VT_DATE (OADate)",
        "float Ratio { get; set; }",
        "short SmallCount { get; set; }",
        "long BigCount { get; set; }",
        "uint ColorValue { get; set; }",
        "// ColorValue: OLE_COLOR",
        // Hidden member present, browsable-never.
        "int SecretMode { get; set; }",
        "EditorBrowsableState.Never",
        // Optional: Missing object vs typed defaults.
        "void AddItem(",
        "UnmanagedType.Struct), " +
            "System.Runtime.InteropServices.Optional] " +
            "object index);",
        "pass System.Type.Missing to omit it",
        "ScrollBarsSettings.flexBoth",
        "string caption = \"hi\"",
        "decimal price = 1.5m",
        "bool enabled = true",
        // ByRef scalars/arrays, ParamArray SAFEARRAY.
        "bool SetText(int col, ref int row, ",
        "ref object value);",
        "bool LoadData(",
        "ref int[] scores",
        "double SumAll(",
        "object[] values);",
        "VarEnum.VT_VARIANT",
        "// ParamArray: pass one SAFEARRAY argument.",
        "void Refresh();",
        "DispId(-550)",
        "void Rows_Method();",
        // Events: DispId methods, ByRef cancel, enum, array.
        "void Click();",
        "DispId(-600)",
        "void BeforeEdit(int row, ",
        "ref bool cancel, " +
            "MuseVB.ActiveX.Generated.InteropLib.EditMode mode);",
        "void LeaveCell(short col, ref short cancel, " +
            "[System.Runtime.InteropServices.MarshalAs(" +
            "System.Runtime.InteropServices.UnmanagedType.BStr)] " +
            "ref string newValue);",
        "void DataLoaded(",
        "string[] names);",
        "// duplicate method AddItem skipped",
    })
        Assert(interop.Contains(text),
            $"interop should contain: {text}");
    foreach (var absent in new[]
    {
        "BackColor", // extender (host-forwarded), skipped
        "Height",    // extender geometry, skipped
        "_NewEnum",  // plumbing
        "QueryInterface", // vtable-only plumbing
        "DispId(99)",     // duplicate AddItem loses
    })
        Assert(!interop.Contains(absent),
            $"interop should not contain: {absent}");
    // ReadOnlyInfo has a getter and no setter.
    var readOnly = interop.IndexOf("string ReadOnlyInfo",
        StringComparison.Ordinal);
    var nextMember = interop.IndexOf("int @volatile",
        StringComparison.Ordinal);
    var readOnlyBlock = interop[readOnly..nextMember];
    Assert(readOnlyBlock.Contains("get;") &&
           !readOnlyBlock.Contains("set;"),
        "read-only property has no setter");

    // Non-control coclass: Height is real, optional Scale is
    // Missing-semantics, no event interface (no events/IID).
    var helper = AxInteropGenerator.Generate(
        library, library.Classes[1]);
    Assert(helper.Contains("public interface _DSpreadHelper") &&
           helper.Contains(
               "Guid(\"CCCCCCCC-0000-0000-0000-00000000000C\")") &&
           helper.Contains("int Height { get; set; }") &&
           helper.Contains("int Compute(int value, ") &&
           helper.Contains("object scale);"),
        "helper interop: " + helper);
});

Check("interop: empty IID skipped; shared names uniquified", () =>
{
    var library = InteropLibrary();
    var noIid = library.Classes[0] with
    {
        DefaultInterfaceId = Guid.Empty,
    };
    var interop = AxInteropGenerator.Generate(library, noIid);
    Assert(interop.Contains("Default interface skipped") &&
           !interop.Contains("public interface _DSpread\n") &&
           !interop.Contains("00000000-0000-0000-0000-000000000000") &&
           interop.Contains("public interface _DSpreadEvents"),
        "empty default IID: event interface only, no Guid.Empty");
    var neither = noIid with { EventInterfaceId = Guid.Empty };
    var commentOnly = AxInteropGenerator.Generate(library, neither);
    Assert(!commentOnly.Contains("namespace") &&
           commentOnly.Contains("Event interface skipped"),
        "both IIDs empty: comments only");

    var shared = new AxTypeLibrary("SharedLib", CoClasses: new[]
    {
        new AxCoClass("First", Guid.NewGuid(),
            DefaultInterface: "_DShared",
            DefaultInterfaceId: Guid.NewGuid()),
        new AxCoClass("Second", Guid.NewGuid(),
            DefaultInterface: "_DShared",
            DefaultInterfaceId: Guid.NewGuid()),
    });
    Assert(AxInteropGenerator.InterfaceNameFor(
               shared, shared.Classes[0]) == "_DShared_First" &&
           AxInteropGenerator.InterfaceNameFor(
               shared, shared.Classes[1]) == "_DShared_Second",
        "shared interface name gets per-coclass suffixes");
});

Check("interop: DefaultInterfaceId JSON round-trip + back-compat", () =>
{
    var library = InteropLibrary();
    var json = AxTypeLibraryJson.SerializeResult(library);
    Assert(json.Contains("\"defaultInterfaceId\""),
        "wire format carries defaultInterfaceId");
    Assert(AxTypeLibraryJson.TryParseResult(json,
               out var parsed, out var error) && parsed is not null,
        "round-trip parses: " + error);
    Assert(parsed!.Classes[0].DefaultInterfaceId ==
               library.Classes[0].DefaultInterfaceId &&
           parsed.Classes[1].DefaultInterfaceId ==
               library.Classes[1].DefaultInterfaceId &&
           parsed.Classes[0].EventInterfaceId ==
               library.Classes[0].EventInterfaceId,
        "default/event interface IIDs survive JSON");

    // Helper JSON from before DefaultInterfaceId existed: the key
    // is absent and must parse as Guid.Empty, not an error.
    var libObj = AxTypeLibraryJson.SerializeLibrary(library);
    foreach (var node in (System.Text.Json.Nodes.JsonArray)
                 libObj["classes"]!)
        ((System.Text.Json.Nodes.JsonObject)node!)
            .Remove("defaultInterfaceId");
    var oldJson = new System.Text.Json.Nodes.JsonObject
    {
        ["ok"] = true,
        ["library"] = libObj,
    }.ToJsonString();
    Assert(AxTypeLibraryJson.TryParseResult(oldJson,
               out var old, out var oldError) && old is not null,
        "old JSON parses: " + oldError);
    Assert(old!.Classes.All(c =>
               c.DefaultInterfaceId == Guid.Empty) &&
           old.Classes[0].Props.Count ==
               library.Classes[0].Props.Count,
        "missing defaultInterfaceId -> Guid.Empty, model intact");
});

Check("interop: facade+types+interop+usage compiles (Roslyn)", () =>
{
    var library = InteropLibrary();
    var usage = """
        using MuseVB.ActiveX.Generated.InteropLib;
        using MuseVB.ActiveX.Generated.InteropLib.Interop;
        sealed class Sink : _DSpreadEvents
        {
            public void Click() { }
            public void BeforeEdit(int row, ref bool cancel,
                EditMode mode) { cancel = mode == EditMode.emEdit; }
            public void LeaveCell(short col, ref short cancel,
                ref string newValue) { }
            public void DataLoaded(string[] names) { }
        }
        static class UseInterop
        {
            static void M(_DSpread grid, _DSpreadHelper helper)
            {
                grid.Rows = 5;
                grid.ScrollBars = ScrollBarsSettings.flexBoth;
                string cell = grid.get_TextMatrix(0);
                grid.set_TextMatrix(0, 1, "x");
                grid.AddItem("a", System.Type.Missing);
                grid.Configure(System.Type.Missing);
                grid.Configure(System.Type.Missing,
                    ScrollBarsSettings.flexBoth, "cap", 2.5m, false);
                int row = 1;
                object value = null;
                bool ok = grid.SetText(1, ref row, ref value);
                int[] scores = new int[0];
                grid.LoadData(new[] { "a" }, ref scores);
                double total = grid.SumAll(new object[] { 1, 2 });
                grid.Font = null;
                grid.Picture = null;
                grid.set_PictureRef(null);
                grid.@volatile = 3;
                grid.WriteOnlySecret = 1;
                string info = grid.ReadOnlyInfo;
                helper.Height = 10;
                int computed = helper.Compute(21, System.Type.Missing);
                var sink = new Sink();
            }
        }
        """;
    var code = usage +
        AxWrapperGenerator.GenerateTypes(library) +
        AxWrapperGenerator.Generate(library, library.Classes[0]) +
        AxWrapperGenerator.Generate(library, library.Classes[1]);
    Assert(code.Contains("public sealed class AxSpread") &&
           code.Contains("public interface _DSpread"),
        "Generate emits facade and interop together");
    var refDir = VbCompiler.FindWindowsDesktopRefDir();
    Assert(refDir is not null, "WindowsDesktop ref pack found");
    var references = new List<Microsoft.CodeAnalysis.MetadataReference>();
    foreach (var path in ((string)AppContext.GetData(
                 "TRUSTED_PLATFORM_ASSEMBLIES")!)
             .Split(Path.PathSeparator))
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(path));
    foreach (var dll in Directory.GetFiles(refDir!, "*.dll"))
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(dll));
    foreach (var name in new[] { "MuseVB.WinForms.dll",
                                 "MuseVB.Runtime.dll" })
    {
        var path = Path.Combine(AppContext.BaseDirectory, name);
        Assert(File.Exists(path), name + " next to WinFormsCheck");
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(path));
    }
    var compilation = Microsoft.CodeAnalysis.CSharp
        .CSharpCompilation.Create("InteropWrapper",
            new[] { Microsoft.CodeAnalysis.CSharp
                .CSharpSyntaxTree.ParseText(code) },
            references,
            new Microsoft.CodeAnalysis.CSharp
                .CSharpCompilationOptions(
                    Microsoft.CodeAnalysis.OutputKind
                        .DynamicallyLinkedLibrary));
    using var stream = new MemoryStream();
    var result = compilation.Emit(stream);
    var errors = result.Diagnostics
        .Where(d => d.Severity ==
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
        .Select(d => d.ToString()).ToList();
    Assert(result.Success && errors.Count == 0,
        "interop compiles: " + string.Join(" | ", errors.Take(5)));
});

Check("interop: project compile emits interop in generated C#", () =>
{
    const string frm = """
        VERSION 5.00
        Begin VB.Form Form1
           Caption = "Interop"
           ClientHeight = 4000
           ClientWidth = 6000
           Begin InteropLib.Spread spr
              Height = 2000
              Left = 120
              Top = 120
              Width = 4000
              Rows = 5
           End
        End
        Option Explicit
        Private Sub Form_Load()
            spr.Rows = 6
            spr.AddItem "x"
            Dim helper As New InteropLib.SpreadHelper
            Debug.Print helper.Compute(21)
        End Sub
        Private Sub spr_Click()
            Debug.Print "clicked"
        End Sub
        """;
    CompileResult result;
    try
    {
        result = VbCompiler.CompileProject(
        new[] { new ModuleInput(frm, "Form1", ModuleKind.Form) },
        "InteropApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[] { InteropLibrary() }));
    }
    catch (CompileException ex)
    {
        throw new InvalidOperationException(string.Join(" | ",
            ex.Message.Split('\n').Take(4)));
    }
    var cs = result.GeneratedCSharp;
    Assert(result.Dll.Length > 0, "dll produced");
    foreach (var text in new[]
    {
        "public sealed class AxSpread",
        "namespace MuseVB.ActiveX.Generated.InteropLib.Interop",
        "public interface _DSpread",
        "Guid(\"AAAAAAAA-0000-0000-0000-00000000000A\")",
        "public interface _DSpreadEvents",
    })
        Assert(cs.Contains(text),
            $"generated C# should contain: {text}");
});


Check("activex: weird typelib names generate compilable C#", () =>
{
    // fpSpr60 setup compile (2026-12-15): generated C# died
    // CS1001/CS1055 with 1428 cascading errors. Every name
    // shape that broke identifier sanitization in one fixture:
    // C# keywords as property/method/event/parameter names
    // (incl. lowering creating a keyword: Event -> event),
    // keyword + get_/set_/EventHandler concatenation,
    // sanitized collisions (Foo-Bar/Foo_Bar), duplicate and
    // value-named parameters, void-typed slots, keyword
    // library/coclass/enum/record/module names.
    var library = new AxTypeLibrary("event",
        Bitness: AxBitness.X86,
        CoClasses: new[]
        {
            new AxCoClass("class", Guid.NewGuid(),
                DefaultInterface: "_Dclass",
                EventInterface: "_DclassEvents",
                DefaultInterfaceId:
                    Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b"),
                EventInterfaceId:
                    Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000c"),
                Properties: new[]
                {
                    new AxProperty("event", 1, AxType.Boolean),
                    new AxProperty("EventEnabled", 2,
                        AxType.Boolean),
                    new AxProperty("Foo-Bar", 3, AxType.Long),
                    new AxProperty("Foo_Bar", 4, AxType.Long),
                    new AxProperty("volatile", 5, AxType.Long,
                        CanPut: false),
                    new AxProperty("ref", 6, AxType.String,
                        CanPutRef: true),
                    new AxProperty("Empty", 7, AxType.Void),
                    new AxProperty("Cells", 8, AxType.String,
                        IndexParameters: new[]
                        {
                            new AxParameter("Value", AxType.Long),
                            new AxParameter("value", AxType.Long),
                        }),
                    new AxProperty("keyword", 9,
                        new AxType(AxVarType.Long,
                            EnumName: "namespace")),
                },
                Methods: new[]
                {
                    new AxMethod("event", 20, AxType.Void, new[]
                    {
                        new AxParameter("Event", AxType.Long),
                        new AxParameter("Ref", AxType.Long),
                        new AxParameter("Value", AxType.Long),
                        new AxParameter("value", AxType.Long),
                        new AxParameter("__args", AxType.Long),
                    }),
                    new AxMethod("get_event", 21, AxType.Long),
                    new AxMethod("Foo-Bar", 22, AxType.Void),
                    new AxMethod("Nothing", 23, AxType.Void, new[]
                    {
                        new AxParameter("Empty", AxType.Void),
                    }),
                },
                Events: new[]
                {
                    new AxEvent("event", 30, new[]
                    {
                        new AxParameter("Event", AxType.Long),
                        new AxParameter("Cancel",
                            new AxType(AxVarType.Boolean,
                                ByRef: true)),
                    }),
                    new AxEvent("Foo-Bar", 31),
                    new AxEvent("Foo_Bar", 32),
                    new AxEvent("Click", -600),
                },
                Constants: new[]
                {
                    new AxConstant("event", 1),
                    new AxConstant("Axclass", 2),
                }),
        },
        Enums: new[]
        {
            new AxEnum("namespace", new[]
            {
                new AxEnumMember("event", 0),
                new AxEnumMember("Foo-Bar", 1),
                new AxEnumMember("Foo_Bar", 1),
            }),
        },
        Modules: new[]
        {
            new AxModule("Constants", new[]
            {
                new AxConstant("Constants", 3),
                new AxConstant("event", "x"),
            }),
        },
        Records: new[]
        {
            new AxRecord("struct", new[]
            {
                new AxRecordField("struct", AxType.Long),
                new AxRecordField("event", AxType.String),
            }),
        });
    var code = AxWrapperGenerator.GenerateTypes(library) +
        AxWrapperGenerator.Generate(library, library.Classes[0]);
    foreach (var bad in new[]
    {
        "get_@event", "set_@event", "@eventEventHandler",
        "Ax@class", "int event", "int ref", "void Empty",
    })
        Assert(!code.Contains(bad),
            $"generated C# must not contain: {bad}");
    var refDir = VbCompiler.FindWindowsDesktopRefDir();
    Assert(refDir is not null, "WindowsDesktop ref pack found");
    var references = new List<Microsoft.CodeAnalysis.MetadataReference>();
    foreach (var path in ((string)AppContext.GetData(
                 "TRUSTED_PLATFORM_ASSEMBLIES")!)
             .Split(Path.PathSeparator))
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(path));
    foreach (var dll in Directory.GetFiles(refDir!, "*.dll"))
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(dll));
    foreach (var name in new[] { "MuseVB.WinForms.dll",
                                 "MuseVB.Runtime.dll" })
        references.Add(Microsoft.CodeAnalysis.MetadataReference
            .CreateFromFile(Path.Combine(
                AppContext.BaseDirectory, name)));
    var compilation = Microsoft.CodeAnalysis.CSharp
        .CSharpCompilation.Create("WeirdNamesWrapper",
            new[] { Microsoft.CodeAnalysis.CSharp
                .CSharpSyntaxTree.ParseText(code) },
            references,
            new Microsoft.CodeAnalysis.CSharp
                .CSharpCompilationOptions(
                    Microsoft.CodeAnalysis.OutputKind
                        .DynamicallyLinkedLibrary));
    using var stream = new MemoryStream();
    var result = compilation.Emit(stream);
    var errors = result.Diagnostics
        .Where(d => d.Severity ==
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
        .Select(d => d.ToString()).ToList();
    Assert(result.Success && errors.Count == 0,
        "weird-names wrapper compiles: " +
        string.Join(" | ", errors.Take(5)));
});

// fpSpread 8 (2026-12-14, Make Setup Package): the facade's event
// delegates name helper coclasses (fpDataObject, CTAppearance)
// that user code never places or Dims. Only form/code-referenced
// coclasses got wrappers, so generated C# failed CS0234. The
// generator must emit the transitive closure of referenced
// non-control coclasses (event/property/method/record slots).
Check("activex: event-arg helper coclasses emitted (closure)", () =>
{
    var library = new AxTypeLibrary(
        "FPUSpreadADO", Guid.NewGuid(), "8.0", "FPSPRU80.ocx",
        AxBitness.X86,
        CoClasses: new[]
        {
            new AxCoClass("fpSpread", Guid.NewGuid(),
                ProgId: "FPUSpreadADO.fpSpread",
                Properties: new[]
                {
                    new AxProperty("MaxCols", 1, AxType.Long),
                    new AxProperty("Appearance", 2,
                        new AxType(AxVarType.Dispatch,
                            "CTAppearance")),
                },
                Methods: new[]
                {
                    new AxMethod("GetDataObject", 3,
                        new AxType(AxVarType.Dispatch,
                            "fpDataObject")),
                },
                Events: new[]
                {
                    new AxEvent("OLEDragDrop", 4, new[]
                    {
                        new AxParameter("Data",
                            new AxType(AxVarType.Dispatch,
                                "fpDataObject")),
                        new AxParameter("Effect",
                            new AxType(AxVarType.Long,
                                ByRef: true)),
                    }),
                    new AxEvent("CTInitializeControl", 5, new[]
                    {
                        new AxParameter("Name", AxType.String),
                        new AxParameter("Appearance",
                            new AxType(AxVarType.Dispatch,
                                "CTAppearance")),
                    }),
                }),
            // Helpers: referenced only from signatures above.
            new AxCoClass("fpDataObject", Guid.NewGuid(),
                IsControl: false,
                Methods: new[]
                {
                    new AxMethod("GetData", 1, AxType.Variant,
                        new[]
                        {
                            new AxParameter("Format", AxType.Long),
                        }),
                    // Transitive: helper referencing another helper.
                    new AxMethod("GetAppearance", 2,
                        new AxType(AxVarType.Dispatch,
                            "CTAppearance")),
                }),
            new AxCoClass("CTAppearance", Guid.NewGuid(),
                IsControl: false,
                Properties: new[]
                {
                    new AxProperty("BackColor", 1, AxType.Long),
                }),
        },
        Records: new[]
        {
            new AxRecord("SpreadCell", new[]
            {
                new AxRecordField("Appearance",
                    new AxType(AxVarType.Dispatch, "CTAppearance")),
            }),
        });
    var referenced = AxWrapperGenerator.ReferencedCoClasses(
        library, library.Classes[0])
        .Select(c => c.Name).OrderBy(n => n).ToList();
    Assert(referenced.SequenceEqual(
               new[] { "CTAppearance", "fpDataObject" }),
        "closure finds event/property/method helpers: " +
        string.Join(",", referenced));
    const string frm = """
        VERSION 5.00
        Begin VB.Form Form1
           Caption = "Spread8"
           ClientHeight = 4000
           ClientWidth = 6000
           Begin FPUSpreadADO.fpSpread spr
              Height = 2000
              Left = 120
              Top = 120
              Width = 4000
              MaxCols = 10
           End
        End
        Option Explicit
        Private Sub Form_Load()
            spr.MaxCols = 12
        End Sub
        """;
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(frm, "Form1", ModuleKind.Form) },
        "Spread8App",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[] { library }));
    var cs = result.GeneratedCSharp;
    Assert(result.Dll.Length > 0, "dll produced (no CS0234)");
    foreach (var text in new[]
    {
        "public sealed class AxfpSpread",
        "public sealed class fpDataObject",
        "public sealed class CTAppearance",
        "MuseVB.ActiveX.Generated.fpDataObject data",
        "MuseVB.ActiveX.Generated.CTAppearance appearance",
        "fpDataObject.Wrap(",
        "CTAppearance.Wrap(",
    })
        Assert(cs.Contains(text),
            $"generated C# should contain: {text}");
});

// F1Book/TTF16 (2026-12-14): plain Make succeeded but every
// non-default deployment failed publish with error WFO1000 on
// generated OCX wrapper properties — the normal compile is a
// direct Roslyn emit (no WinForms analyzer), the deploy path
// recompiles through the SDK where WFO1000 is an error. The
// generated properties must carry DesignerSerializationVisibility
// .Hidden, and the deploy temp project must keep severity parity.
Check("deploy: OCX wrapper builds under SDK with WFO1000 as error", () =>
{
    var frm = FlexGridFrm + """

        Public Property Get Title() As String
            Title = "grid"
        End Property
        """;
    var result = VbCompiler.CompileProject(
        new[] { new ModuleInput(frm, "Form1", ModuleKind.Form) },
        "DeployApp",
        new CompileOptions(WinForms: true, StartupForm: "Form1",
            ActiveXTypeLibraries: new[]
            {
                FlexGridLibrary(AxBitness.X86),
            }));
    var cs = result.GeneratedCSharp;
    const string hidden =
        "[System.ComponentModel.DesignerSerializationVisibility(" +
        "System.ComponentModel.DesignerSerializationVisibility" +
        ".Hidden)]";
    foreach (var text in new[]
    {
        hidden + "\n        public int Rows",
        hidden + "\n        public new string Text",
        hidden + "\n    public string Title",
    })
        Assert(cs.Contains(text),
            $"generated property carries Hidden: {text}");

    var xml = DeploymentPublish.ProjectXml("DeployApp",
        "r.dll", "w.dll", null, "win-x86");
    Assert(xml.Contains("<NoWarn>$(NoWarn);WFO1000</NoWarn>") &&
           xml.Contains(
               "<TreatWarningsAsErrors>false</TreatWarningsAsErrors>"),
        "deploy temp project keeps warning-severity parity");

    // Real SDK build of the deploy temp project with the NoWarn
    // guard stripped and warnings as errors: passes only if the
    // generated surface itself is WFO1000-clean.
    var dir = Path.Combine(Path.GetTempPath(),
        "musevb-wfo1000-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var baseDir = AppContext.BaseDirectory;
        var projectXml = DeploymentPublish.ProjectXml("DeployApp",
                Path.Combine(baseDir, "MuseVB.Runtime.dll"),
                Path.Combine(baseDir, "MuseVB.WinForms.dll"))
            .Replace("<NoWarn>$(NoWarn);WFO1000</NoWarn>", "");
        var projectPath = Path.Combine(dir, "DeployApp.csproj");
        File.WriteAllText(projectPath, projectXml);
        File.WriteAllText(Path.Combine(dir, "DeployApp.cs"), cs);
        var dotnet = Environment.ProcessPath is { Length: > 0 } host &&
                     Path.GetFileNameWithoutExtension(host)
                         .StartsWith("dotnet",
                             StringComparison.OrdinalIgnoreCase)
            ? host : "dotnet";
        var start = new System.Diagnostics.ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = dir,
        };
        foreach (var arg in new[]
                 {
                     "build", projectPath, "-c", "Release",
                     "--nologo", "-v", "q",
                     "-p:TreatWarningsAsErrors=true",
                     "-warnaserror:WFO1000",
                     "-p:RestoreIgnoreFailedSources=true",
                 })
            start.ArgumentList.Add(arg);
        start.Environment["DOTNET_SYSTEM_NET_DISABLEIPV6"] = "true";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process =
            System.Diagnostics.Process.Start(start)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(240_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException(
                "SDK build of deploy project timed out");
        }
        var output = outputTask.Result + errorTask.Result;
        Assert(!output.Contains("WFO1000"),
            "no WFO1000 in SDK build: " +
            string.Join(" / ", output.Split('\n')
                .Where(l => l.Contains("WFO1000")).Take(3)));
        Assert(process.ExitCode == 0,
            "SDK build with warnings as errors succeeds: " +
            string.Join(" / ", output.Split('\n').TakeLast(5)));
    }
    finally { Directory.Delete(dir, recursive: true); }
});

// Regression (2026-12-14 Windows test, F1Book/TTF16): a win-x86
// self-contained-single-file exe compiled fine but Windows said
// "This app can't run on your PC". Post-publish stamping appended
// a new .rsrc section after the ~100MB bundle overlay (the
// publish .rsrc holds a ~1.2MB RCDATA, so the version+icon tree
// never fits in place). The icon must go in via ApplicationIcon
// before bundling, version via assembly attributes, and the only
// post-publish edit is the in-place InternalName patch.
Check("deploy: win-x86 self-contained single file stays runnable-shaped", () =>
{
    var result = VbCompiler.CompileProject(
        new[]
        {
            new ModuleInput(Program.SyntheticFrm, "frmSynthetic",
                ModuleKind.Form),
        },
        "DeployApp",
        new CompileOptions(WinForms: true,
            StartupForm: "frmSynthetic",
            Version: new VersionInfo(2, 3, 4,
                Company: "Acme Corp", ProductName: "MyApp"),
            ProjectIcon: DefaultIcon.Bytes));
    var dir = Path.Combine(Path.GetTempPath(),
        "musevb-sc-single-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var baseDir = AppContext.BaseDirectory;
        File.WriteAllBytes(Path.Combine(dir, "musevb-app.ico"),
            DefaultIcon.Bytes);
        var projectPath = Path.Combine(dir, "DeployApp.csproj");
        File.WriteAllText(projectPath,
            DeploymentPublish.ProjectXml("DeployApp",
                Path.Combine(baseDir, "MuseVB.Runtime.dll"),
                Path.Combine(baseDir, "MuseVB.WinForms.dll"),
                null, "win-x86", null, false, "musevb-app.ico"));
        File.WriteAllText(Path.Combine(dir, "DeployApp.cs"),
            result.GeneratedCSharp);
        var publishDir = Path.Combine(dir, "publish");
        var dotnet = Environment.ProcessPath is { Length: > 0 } host &&
                     Path.GetFileNameWithoutExtension(host)
                         .StartsWith("dotnet",
                             StringComparison.OrdinalIgnoreCase)
            ? host : "dotnet";
        var start = new System.Diagnostics.ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = dir,
        };
        foreach (var arg in DeploymentPublish.PublishArguments(
                     DeploymentMode.SelfContainedSingleFile,
                     projectPath, publishDir, "win-x86"))
            start.ArgumentList.Add(arg);
        start.Environment["DOTNET_SYSTEM_NET_DISABLEIPV6"] = "true";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        using var process =
            System.Diagnostics.Process.Start(start)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(600_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException(
                "win-x86 single-file publish timed out");
        }
        var output = outputTask.Result + errorTask.Result;
        Assert(process.ExitCode == 0,
            "win-x86 self-contained-single-file publish succeeds: " +
            string.Join(" / ", output.Split('\n').TakeLast(5)));

        var exe = File.ReadAllBytes(
            Path.Combine(publishDir, "DeployApp.exe"));
        // PE machine must be I386 (win-x86 apphost + payload).
        var peOffset = BitConverter.ToInt32(exe, 0x3C);
        Assert(BitConverter.ToUInt16(exe, peOffset + 4) == 0x014C,
            "exe machine type is I386");
        Assert(PeVersionResource.HasSingleFileBundle(
                   exe, out var bundleOffset) &&
               bundleOffset > 0 && bundleOffset < exe.Length,
            "single-file bundle header inside the file");
        // No section raw data after the bundle header: nothing
        // was appended after the bundle overlay.
        var sectionCount = BitConverter.ToUInt16(exe, peOffset + 6);
        var optionalSize = BitConverter.ToUInt16(exe, peOffset + 20);
        var sectionTable = peOffset + 24 + optionalSize;
        for (var i = 0; i < sectionCount; i++)
        {
            var o = sectionTable + i * 40;
            var rawSize = BitConverter.ToUInt32(exe, o + 16);
            var rawPointer = BitConverter.ToUInt32(exe, o + 20);
            Assert(rawPointer + rawSize <= exe.Length,
                $"section {i} raw range inside the file");
            Assert(rawSize == 0 || rawPointer < bundleOffset,
                $"section {i} not appended after the bundle");
        }
        // Icon + version + manifest stamped by the SDK pre-bundle.
        var icon = PeVersionResource.TryReadIcon(exe);
        Assert(icon is { ImageCount: 7 },
            "exe carries the ApplicationIcon icon");
        var info = PeVersionResource.TryRead(exe);
        Assert(info is not null &&
               info.Strings.TryGetValue("CompanyName",
                   out var company) && company == "Acme Corp" &&
               info.FixedFileVersion == "2.3.4.0",
            "exe carries version info from assembly attributes");
        Assert(info!.ResourceTypes.Contains(24),
            "manifest present");
        // In-place name patch: same length, bundle untouched.
        var patched = PeVersionResource.PatchVersionFileNames(
            exe, "DeployApp.exe");
        Assert(patched.Length == exe.Length,
            "name patch does not change file length");
        var patchedInfo = PeVersionResource.TryRead(patched);
        Assert(patchedInfo is not null &&
               patchedInfo.Strings.TryGetValue("InternalName",
                   out var internalName) &&
               internalName == "DeployApp.exe" &&
               patchedInfo.Strings.TryGetValue("OriginalFilename",
                   out var original) && original == "DeployApp.exe",
            "InternalName/OriginalFilename patched to exe name");
        Assert(PeVersionResource.HasSingleFileBundle(
                   patched, out var patchedBundle) &&
               patchedBundle == bundleOffset,
            "bundle header offset unchanged by patch");
        // Full re-stamp of a bundled exe must never append a
        // section after the bundle: it either fits in place
        // (same length, bundle offset unchanged) or refuses.
        try
        {
            var restamped = PeVersionResource.Stamp(exe,
                new VersionInfo(), "DeployApp.exe", "DeployApp",
                DefaultIcon.Bytes);
            Assert(restamped.Length == exe.Length &&
                   PeVersionResource.HasSingleFileBundle(
                       restamped, out var restampedBundle) &&
                   restampedBundle == bundleOffset,
                "re-stamp in place keeps length + bundle offset");
        }
        catch (CompileException ex)
        {
            Assert(ex.Message.Contains("single-file bundle"),
                "Stamp refuses to append after the bundle: " +
                ex.Message);
        }
    }
    finally { Directory.Delete(dir, recursive: true); }
});

Console.WriteLine(failures == 0
    ? $"WinFormsCheck: {checks}/{checks} passed"
    : $"WinFormsCheck: {checks - failures}/{checks} passed, {failures} failed");
return failures;

// Synthetic form exercising the whole phase-3A mapping. Kept as a
// raw string at the bottom so the checks above read cleanly.
partial class Program
{
    internal const string SyntheticFrm = """
        VERSION 5.00
        Object = "{831FDD16-0C5C-11D2-A9FC-0000F8754DA1}#2.0#0"; "MSCOMCTL.OCX"
        Begin VB.Form frmSynthetic
           BackColor       =   &H80000005&
           Caption         =   "Synthetic ""quoted"" form"
           ClientHeight    =   6000
           ClientLeft      =   0
           ClientTop       =   0
           ClientWidth     =   9000
           Begin VB.Menu mnuFile
              Caption         =   "&File"
              Begin VB.Menu mnuOpen
                 Caption         =   "&Open"
                 Shortcut        =   15
              End
              Begin VB.Menu mnuRecent
                 Caption         =   "Recent"
                 Begin VB.Menu mnuRecent1
                    Caption         =   "one.txt"
                    Checked         =   -1  'True
                 End
              End
              Begin VB.Menu mnuExit
                 Caption         =   "E&xit"
              End
           End
           Begin VB.Label lblTitle
              Alignment       =   2
              BackStyle       =   0
              Caption         =   "Title"
              BeginProperty Font
                 Name            =   "MS Sans Serif"
                 Size            =   12
                 Charset         =   0
                 Weight          =   700
                 Underline       =   0   'False
                 Italic          =   0   'False
                 Strikethrough   =   0   'False
              EndProperty
              Height          =   400
              Left            =   120
              Top             =   120
              Width           =   3000
           End
           Begin VB.TextBox txtName
              Height          =   300
              Left            =   120
              MaxLength       =   20
              PasswordChar    =   "*"
              Text            =   ""
              Top             =   600
              Width           =   3000
           End
           Begin VB.Frame fraOptions
              Caption         =   "Options"
              Height          =   1200
              Left            =   120
              Top             =   1080
              Width           =   3000
              Begin VB.OptionButton optOne
                 Caption         =   "One"
                 Height          =   300
                 Left            =   120
                 Top             =   300
                 Value           =   -1  'True
                 Width           =   1200
              End
              Begin VB.OptionButton optTwo
                 Caption         =   "Two"
                 Height          =   300
                 Left            =   120
                 Top             =   700
                 Width           =   1200
              End
           End
           Begin VB.CheckBox chkGray
              Caption         =   "Grayed"
              Enabled         =   -1  'True
              Height          =   300
              Left            =   120
              Top             =   2400
              Value           =   2
              Width           =   1500
           End
           Begin VB.ComboBox cboChoice
              Height          =   300
              Left            =   1800
              Style           =   2
              Top             =   2400
              Width           =   1500
           End
           Begin VB.ListBox lstPick
              Height          =   900
              Left            =   3600
              MultiSelect     =   2
              Sorted          =   -1  'True
              Top             =   120
              Width           =   2000
           End
           Begin VB.CommandButton cmdDigit
              Caption         =   "0"
              Height          =   300
              Index           =   0
              Left            =   3600
              Top             =   1200
              Width           =   400
           End
           Begin VB.CommandButton cmdDigit
              Caption         =   "1"
              Height          =   300
              Index           =   1
              Left            =   4080
              Top             =   1200
              Width           =   400
           End
           Begin VB.CommandButton cmdDigit
              Caption         =   "2"
              Height          =   300
              Index           =   2
              Left            =   4560
              Top             =   1200
              Width           =   400
           End
           Begin VB.CommandButton cmdOk
              Caption         =   "OK"
              Default         =   -1  'True
              Height          =   400
              Left            =   3600
              Top             =   1800
              Width           =   1000
           End
           Begin VB.PictureBox picCanvas
              Height          =   1500
              Left            =   5880
              Picture         =   "Synthetic.frx":0000
              Top             =   120
              Width           =   3000
              Begin VB.Shape shpBox
                 FillColor       =   &H000000FF&
                 FillStyle       =   0
                 Height          =   600
                 Left            =   120
                 Shape           =   2
                 Top            =   120
                 Width           =   900
              End
              Begin VB.Line linDiag
                 BorderColor     =   &H00FF0000&
                 X1              =   120
                 X2              =   2400
                 Y1              =   120
                 Y2              =   1200
              End
           End
           Begin VB.HScrollBar hsbLevel
              Height          =   300
              LargeChange     =   10
              Left            =   5880
              Max             =   100
              Min             =   0
              SmallChange     =   1
              Top             =   1800
              Value           =   25
              Width           =   3000
           End
           Begin VB.VScrollBar vsbLevel
              Height          =   1500
              Left            =   8520
              Max             =   50
              Top             =   120
              Width           =   300
           End
           Begin MSDataGridLib.DataGrid gridData
              Caption         =   "Data"
              Height          =   1200
              Left            =   120
              Top             =   3000
              Width           =   4500
           End
           Begin VB.Image imgLogo
              Height          =   600
              Left            =   5880
              Stretch         =   -1  'True
              Top             =   2400
              Width           =   1200
           End
           Begin VB.Timer tmrTick
              Enabled         =   0   'False
              Interval        =   500
              Left            =   8400
              Top             =   5400
           End
        End
        Attribute VB_Name = "frmSynthetic"
        Option Explicit

        Private Sub Form_Load()
            Caption = "Loaded"
            Me.Caption = Caption & "!"
            cboChoice.AddItem "Alpha"
            cboChoice.AddItem "Beta"
            cboChoice.ListIndex = 0
            lblTitle.Caption = cboChoice.List(0)
            lstPick.AddItem "x"
            lstPick.Selected(0) = True
            lstPick.ItemData(0) = 42
            Dim rows(1 To 2, 1 To 2) As String
            rows(1, 1) = "a"
            rows(1, 2) = "b"
            rows(2, 1) = "c"
            rows(2, 2) = "d"
            gridData.DataSource = rows
            lblTitle.BackColor = RGB(255, 0, 0)
            picCanvas.Picture = LoadPicture("")
            If chkGray.Value = 2 Then optOne.Value = True
            hsbLevel.Value = 30
        End Sub

        Private Sub cmdDigit_Click(Index As Integer)
            txtName.Text = txtName.Text & CStr(Index)
            lblTitle.Caption = CStr(cmdDigit.Count)
        End Sub

        Private Sub cmdOk_Click()
            Dim answer As Integer
            answer = MsgBox("Proceed?", vbYesNo + vbQuestion, "Synthetic")
            If answer = vbYes Then
                Dim name As String
                name = InputBox("Name?", "Synthetic", "default")
                txtName.Text = name
            End If
        End Sub

        Private Sub mnuExit_Click()
            Unload Me
        End Sub

        Private Sub tmrTick_Timer()
            lblTitle.Caption = Format(Now, "HH:mm:ss")
        End Sub

        Private Sub txtName_KeyPress(KeyAscii As Integer)
            If KeyAscii = 13 Then KeyAscii = 0
        End Sub

        Private Sub Form_Unload(Cancel As Integer)
            If txtName.Text = "keep" Then Cancel = 1
        End Sub
        """;
}
