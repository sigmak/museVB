using MuseVB.Compiler;

// Phase 2 conformance cases: On Error/Err/Resume, file I/O, classes/
// Implements/events, DotNet direct-call lowering, plus expanded
// builtin/operator coverage adapted from the interpreter test spec.
public static partial class Cases
{
    private static Case T(string name, string body, string expected) =>
        new(name, "Option Explicit\n\nPublic Sub Main()\n" + body + "\nEnd Sub\n",
            expected, TempDir: true);

    private static Case H(string name, string body, string expected) =>
        new(name, "Option Explicit\n\nPublic Sub Main()\n" + body + "\nEnd Sub\n",
            expected, Http: true);

    private static Case P(string name, string mainSource,
        List<ModuleInput> modules, string expected, bool tempDir = false) =>
        new(name, mainSource, expected, Modules: modules, TempDir: tempDir);

    private static ModuleInput Cls(string name, string source) =>
        new(source, name, ModuleKind.Class);

    private static ModuleInput Bas(string name, string source) =>
        new(source, name, ModuleKind.Standard);

    public static readonly List<Case> Phase2 = new()
    {
        // ---- On Error / Err / Resume ------------------------------------
        C("OnErrorGoTo", """
            Dim x As Long
            On Error GoTo Handler
            x = 10 \ 0
            Debug.Print "not reached"
            Exit Sub
            Handler:
            Debug.Print "err " & Err.Number
            Debug.Print Err.Description
            """, "err 11\nDivision by zero"),
        C("OnErrorResumeNext", """
            Dim x As Long
            On Error Resume Next
            x = 10 \ 0
            Debug.Print "x=" & x
            Debug.Print "err=" & Err.Number
            """, "x=0\nerr=11"),
        C("ResumeRetry", """
            Dim d As Long
            Dim x As Long
            On Error GoTo Handler
            x = 10 \ d
            Debug.Print "x=" & x
            Exit Sub
            Handler:
            d = 2
            Resume
            """, "x=5"),
        C("ResumeNextStmt", """
            Dim x As Long
            On Error GoTo Handler
            x = 10 \ 0
            Debug.Print "after x=" & x
            Exit Sub
            Handler:
            Resume Next
            """, "after x=0"),
        C("ResumeLabel", """
            Dim x As Long
            On Error GoTo Handler
            x = 10 \ 0
            Debug.Print "skipped"
            Done:
            Debug.Print "done"
            Exit Sub
            Handler:
            Resume Done
            """, "done"),
        C("OnErrorGoTo0", """
            Dim x As Long
            On Error Resume Next
            x = 10 \ 0
            On Error GoTo 0
            x = 10 \ 0
            Debug.Print "not reached"
            """, "Run-time error '11': Division by zero"),
        C("ErrRaise", """
            On Error GoTo Handler
            Err.Raise 513, , "custom failure"
            Exit Sub
            Handler:
            Debug.Print Err.Number & ": " & Err.Description
            """, "513: custom failure"),
        C("ErrorStatement", """
            On Error GoTo Handler
            Error 53
            Exit Sub
            Handler:
            Debug.Print Err.Number & ": " & Err.Description
            """, "53: File not found"),
        C("ErrClear", """
            Dim x As Long
            On Error Resume Next
            x = 10 \ 0
            Err.Clear
            Debug.Print Err.Number
            """, "0"),
        C("ResumeNextInLoop", """
            Dim i As Long
            Dim x As Long
            On Error Resume Next
            For i = 1 To 3
                x = 10 \ (i - 2)
                Debug.Print i & ":" & x
            Next
            """, "1:-10\n2:-10\n3:10"),
        C("HandlerErrorPropagates", """
            Dim x As Long
            On Error GoTo Handler
            x = 10 \ 0
            Exit Sub
            Handler:
            x = 10 \ 0
            """, "Run-time error '11': Division by zero"),
        C("ResumeWithoutError", """
            Resume
            """, "Run-time error '20': Resume without error"),
        C("DivideByZeroSlash", """
            Dim x As Double
            On Error GoTo Handler
            x = 1 / 0
            Exit Sub
            Handler:
            Debug.Print Err.Number
            """, "11"),
        C("SubscriptError", """
            Dim a(1 To 3) As Long
            On Error GoTo Handler
            a(9) = 1
            Exit Sub
            Handler:
            Debug.Print Err.Number
            """, "9"),

        // ---- File I/O -----------------------------------------------------
        T("FileWriteRead", """
            Dim line As String
            Open "note.txt" For Output As #1
            Print #1, "hello"
            Print #1, "world"
            Close #1
            Open "note.txt" For Input As #1
            Do While Not EOF(1)
                Line Input #1, line
                Debug.Print line
            Loop
            Close #1
            """, "hello\nworld"),
        T("FileAppend", """
            Dim line As String
            Dim count As Long
            Open "log.txt" For Output As #1
            Print #1, "one"
            Close #1
            Open "log.txt" For Append As #1
            Print #1, "two"
            Close #1
            Open "log.txt" For Input As #1
            Do While Not EOF(1)
                Line Input #1, line
                count = count + 1
            Loop
            Close #1
            Debug.Print count
            """, "2"),
        T("WriteInputRoundtrip", """
            Dim s As String
            Dim n As Long
            Dim b As Boolean
            Open "data.txt" For Output As #1
            Write #1, "a,b", 42, True
            Close #1
            Open "data.txt" For Input As #1
            Input #1, s, n, b
            Close #1
            Debug.Print s & "|" & n & "|" & b
            """, "a,b|42|True"),
        T("FreeFileVariable", """
            Dim f As Long
            Dim line As String
            f = FreeFile
            Open "free.txt" For Output As #f
            Print #f, "via freefile"
            Close #f
            Open "free.txt" For Input As #f
            Line Input #f, line
            Close #f
            Debug.Print line
            """, "via freefile"),
        T("PrintZones", """
            Dim line As String
            Open "zones.txt" For Output As #1
            Print #1, "a", "b"
            Close #1
            Open "zones.txt" For Input As #1
            Line Input #1, line
            Close #1
            Debug.Print "[" & line & "]"
            Debug.Print Len(line)
            """, "[a             b]\n15"),
        T("FileNotFoundErr", """
            Dim line As String
            On Error GoTo Handler
            Open "missing-xyz.txt" For Input As #1
            Exit Sub
            Handler:
            Debug.Print Err.Number
            """, "53"),
        T("InputPastEof", """
            Dim line As String
            Open "one.txt" For Output As #1
            Print #1, "only"
            Close #1
            On Error GoTo Handler
            Open "one.txt" For Input As #1
            Line Input #1, line
            Line Input #1, line
            Close #1
            Exit Sub
            Handler:
            Debug.Print Err.Number
            """, "62"),
        T("ResetCloses", """
            Dim line As String
            Open "reset.txt" For Output As #1
            Print #1, "flushed"
            Reset
            Open "reset.txt" For Input As #1
            Line Input #1, line
            Close #1
            Debug.Print line
            """, "flushed"),

        // ---- With / While / Erase / Like / Option Compare ----------------
        Full("WithBlock", """
            Option Explicit
            Private Type Point
                X As Long
                Y As Long
            End Type
            Public Sub Main()
                Dim p As Point
                With p
                    .X = 3
                    .Y = 4
                End With
                Debug.Print p.X + p.Y
            End Sub
            """, "7"),
        C("WhileWend", """
            Dim i As Long
            Dim total As Long
            i = 1
            While i <= 4
                total = total + i
                i = i + 1
            Wend
            Debug.Print total
            """, "10"),
        C("EraseArray", """
            Dim a(1 To 3) As Long
            a(2) = 9
            Erase a
            Debug.Print a(2)
            Dim b() As Long
            ReDim b(2)
            Erase b
            On Error Resume Next
            Debug.Print UBound(b)
            Debug.Print Err.Number
            """, "0\n9"),
        Full("OptionCompareText", """
            Option Explicit
            Option Compare Text
            Public Sub Main()
                Debug.Print "ABC" = "abc"
                Debug.Print InStr("Hello", "ELL")
                Debug.Print "apple" Like "APP*"
            End Sub
            """, "True\n2\nTrue"),
        C("LikeOperator", """
            Debug.Print "abc123" Like "abc###"
            Debug.Print "Hello" Like "H*o"
            Debug.Print "a" Like "[!b]"
            Debug.Print "5" Like "[0-9]"
            Debug.Print "abc" Like "a?c"
            """, "True\nTrue\nTrue\nTrue\nTrue"),
        C("RandomizeRange", """
            Randomize 42
            Debug.Print Rnd >= 0 And Rnd < 1
            """, "True"),
        C("GoToLabel", """
            Dim i As Long
            Again:
            i = i + 1
            If i < 3 Then GoTo Again
            Debug.Print i
            """, "3"),

        // ---- Classes / Implements / events -------------------------------
        P("ClassBasic", """
            Option Explicit
            Public Sub Main()
                Dim c As New Counter
                c.Increment
                c.Increment
                Debug.Print c.Value
            End Sub
            """,
            new() { Cls("Counter", """
                Option Explicit
                Private mValue As Long
                Public Sub Increment()
                    mValue = mValue + 1
                End Sub
                Public Property Get Value() As Long
                    Value = mValue
                End Property
                """) },
            "2"),
        P("ClassInitialize", """
            Option Explicit
            Public Sub Main()
                Dim c As Counter
                Set c = New Counter
                Debug.Print c.Value
                Debug.Print c Is Nothing
                Set c = Nothing
                Debug.Print c Is Nothing
            End Sub
            """,
            new() { Cls("Counter", """
                Option Explicit
                Private mValue As Long
                Private Sub Class_Initialize()
                    mValue = 100
                End Sub
                Public Property Get Value() As Long
                    Value = mValue
                End Property
                """) },
            "100\nFalse\nTrue"),
        P("PropertyGetLet", """
            Option Explicit
            Public Sub Main()
                Dim t As New Temperature
                t.Celsius = 25
                Debug.Print t.Celsius
                Debug.Print t.Fahrenheit
            End Sub
            """,
            new() { Cls("Temperature", """
                Option Explicit
                Private mCelsius As Double
                Public Property Get Celsius() As Double
                    Celsius = mCelsius
                End Property
                Public Property Let Celsius(ByVal v As Double)
                    mCelsius = v
                End Property
                Public Property Get Fahrenheit() As Double
                    Fahrenheit = mCelsius * 9 / 5 + 32
                End Property
                """) },
            "25\n77"),
        P("PropertySet", """
            Option Explicit
            Public Sub Main()
                Dim c As New Counter
                Dim h As New Holder
                c.Increment
                Set h.Item = c
                Debug.Print h.Item.Value
            End Sub
            """,
            new()
            {
                Cls("Counter", """
                    Option Explicit
                    Private mValue As Long
                    Public Sub Increment()
                        mValue = mValue + 1
                    End Sub
                    Public Property Get Value() As Long
                        Value = mValue
                    End Property
                    """),
                Cls("Holder", """
                    Option Explicit
                    Private mItem As Counter
                    Public Property Get Item() As Counter
                        Set Item = mItem
                    End Property
                    Public Property Set Item(ByVal v As Counter)
                        Set mItem = v
                    End Property
                    """),
            },
            "1"),
        P("ImplementsBasic", """
            Option Explicit
            Public Sub Main()
                Dim s As IShape
                Set s = New Circle
                Debug.Print s.Area()
                Debug.Print s.Name
            End Sub
            """,
            new()
            {
                Cls("IShape", """
                    Option Explicit
                    Public Function Area() As Double
                    End Function
                    Public Property Get Name() As String
                    End Property
                    """),
                Cls("Circle", """
                    Option Explicit
                    Implements IShape
                    Private Function IShape_Area() As Double
                        IShape_Area = 3.14
                    End Function
                    Private Property Get IShape_Name() As String
                        IShape_Name = "circle"
                    End Property
                    """),
            },
            "3.14\ncircle"),
        P("WithEventsHandler", """
            Option Explicit
            Private WithEvents Src As Counter
            Public Sub Main()
                Set Src = New Counter
                Src.Increment
                Src.Increment
            End Sub
            Private Sub Src_Changed(ByVal newValue As Long)
                Debug.Print "changed " & newValue
            End Sub
            """,
            new() { Cls("Counter", """
                Option Explicit
                Public Event Changed(ByVal newValue As Long)
                Private mValue As Long
                Public Sub Increment()
                    mValue = mValue + 1
                    RaiseEvent Changed(mValue)
                End Sub
                """) },
            "changed 1\nchanged 2"),
        P("RaiseEventByRef", """
            Option Explicit
            Private WithEvents Src As Emitter
            Public Sub Main()
                Set Src = New Emitter
                Src.Fire
            End Sub
            Private Sub Src_Ping(ByRef n As Long)
                n = n + 41
            End Sub
            """,
            new() { Cls("Emitter", """
                Option Explicit
                Public Event Ping(ByRef n As Long)
                Public Sub Fire()
                    Dim v As Long
                    v = 1
                    RaiseEvent Ping(v)
                    Debug.Print v
                End Sub
                """) },
            "42"),
        P("MeKeyword", """
            Option Explicit
            Public Sub Main()
                Dim c As New Counter
                Debug.Print c.SelfIsMe()
                Debug.Print TypeOf c Is Counter
            End Sub
            """,
            new() { Cls("Counter", """
                Option Explicit
                Public Function SelfIsMe() As Boolean
                    SelfIsMe = Me Is Me
                End Function
                """) },
            "True\nTrue"),
        P("TwoInstances", """
            Option Explicit
            Public Sub Main()
                Dim a As New Counter
                Dim b As New Counter
                a.Increment
                a.Increment
                b.Increment
                Debug.Print a.Value & ":" & b.Value
            End Sub
            """,
            new() { Cls("Counter", """
                Option Explicit
                Private mValue As Long
                Public Sub Increment()
                    mValue = mValue + 1
                End Sub
                Public Property Get Value() As Long
                    Value = mValue
                End Property
                """) },
            "2:1"),
        P("CrossModuleCall", """
            Option Explicit
            Public Sub Main()
                Debug.Print MathTools.DoubleIt(21)
                Debug.Print TripleIt(10)
            End Sub
            """,
            new() { Bas("MathTools", """
                Option Explicit
                Public Function DoubleIt(ByVal n As Long) As Long
                    DoubleIt = n * 2
                End Function
                Public Function TripleIt(ByVal n As Long) As Long
                    TripleIt = n * 3
                End Function
                """) },
            "42\n30"),

        // ---- DotNet direct-call lowering ---------------------------------
        C("DotNetCallStatic", """
            Debug.Print DotNet.Call("System.Math", "Max", 3, 7)
            Debug.Print DotNet.Call("System.String", "Concat", "Muse", "VB")
            """, "7\nMuseVB"),
        C("DotNetStaticProperty", """
            Debug.Print DotNet.Call("System.Environment", "TickCount") > 0
            """, "True"),
        C("DotNetNewList", """
            Dim list As Object
            Set list = DotNet.New("System.Collections.Generic.List`1[System.String]")
            list.Add "apple"
            DotNet.Invoke list, "Add", "banana"
            Debug.Print list.Count
            Debug.Print DotNet.Invoke(list, "get_Item", 1)
            """, "2\nbanana"),
        C("DotNetTryParseOut", """
            Dim ok As Boolean
            Dim x As Long
            ok = DotNet.Call("System.Int32", "TryParse", "42", x)
            Debug.Print ok & ":" & x
            """, "True:42"),
        C("DotNetJsonRoundtrip", """
            Dim list As Object
            Dim json As String
            Dim arr() As String
            Set list = DotNet.New("System.Collections.Generic.List`1[System.String]")
            list.Add "kim"
            list.Add "lee"
            json = DotNet.JsonSerialize(list)
            Debug.Print json
            arr = DotNet.JsonDeserialize(json, "System.Collections.Generic.List`1[System.String]")
            Debug.Print arr(0) & ":" & UBound(arr)
            """, "[\"kim\",\"lee\"]\nkim:1"),
        H("DotNetHttpGet", """
            Debug.Print DotNet.HttpGet("http://127.0.0.1:{PORT}/")
            """, "hello-http"),
        H("DotNetHttpPost", """
            Debug.Print DotNet.HttpPost("http://127.0.0.1:{PORT}/", "ping")
            """, "echo:ping"),
        C("DotNetCallGeneric", """
            Dim list As Object
            Set list = DotNet.New("System.Collections.Generic.List`1[System.String]")
            list.Add "a"
            list.Add "b"
            list.Add "c"
            Debug.Print DotNet.CallGeneric("System.Linq.Enumerable", "Count", "System.String", list)
            """, "3"),
        T("DotNetFileIO", """
            DotNet.Call "System.IO.File", "WriteAllText", "dotnet.txt", "from dotnet"
            Debug.Print DotNet.Call("System.IO.File", "Exists", "dotnet.txt")
            Debug.Print DotNet.Call("System.IO.File", "ReadAllText", "dotnet.txt")
            """, "True\nfrom dotnet"),
        C("DotNetVariableNameFallback", """
            Dim t As String
            Dim m As String
            t = "System.Math"
            m = "Max"
            Debug.Print DotNet.Call(t, m, 2, 9)
            """, "9"),
        C("DotNetStringBuilder", """
            Dim sb As Object
            Set sb = DotNet.New("System.Text.StringBuilder")
            sb.Append "Muse"
            sb.Append "VB"
            Debug.Print sb.ToString()
            """, "MuseVB"),
        new("DotNetUnknownMethodCompileError",
            "Option Explicit\n\nPublic Sub Main()\n" +
            "    Debug.Print DotNet.Call(\"System.Math\", \"NoSuchMethod\", 1)\nEnd Sub\n",
            "", ExpectCompileError: "not found"),
        new("UndeclaredVariableCompileError",
            "Option Explicit\n\nPublic Sub Main()\n" +
            "    Debug.Print nosuchvar\nEnd Sub\n",
            "", ExpectCompileError: "Undeclared"),

        // ---- Expanded builtins / operators --------------------------------
        C("DateAddDiff", """
            Dim d As Date
            d = DateAdd("d", 1, #1/1/2026#)
            Debug.Print Format(d, "yyyy-mm-dd")
            Debug.Print DateDiff("d", #1/1/2026#, #1/11/2026#)
            """, "2026-01-02\n10"),
        C("FormatNumbers", """
            Debug.Print Format(1234.5, "#,##0.00")
            Debug.Print Format(0.25, "0%")
            Debug.Print Format(3.14159, "0.00")
            """, "1,234.50\n25%\n3.14"),
        C("HexOctVal", """
            Debug.Print Hex(255)
            Debug.Print Oct(8)
            Debug.Print Val("12.5x")
            """, "FF\n10\n12.5"),
        C("StringMore", """
            Debug.Print StrReverse("abc")
            Debug.Print InStrRev("a/b/c", "/")
            Debug.Print "[" & LTrim("  x  ") & "]"
            Debug.Print Replace("aaa", "a", "b", 1, 2)
            """, "cba\n4\n[x  ]\nbba"),
        C("RoundBankers", """
            Debug.Print Round(2.5)
            Debug.Print Round(3.5)
            Debug.Print Round(3.14159, 2)
            """, "2\n4\n3.14"),
        C("SgnAbsIntFix", """
            Debug.Print Sgn(-5)
            Debug.Print Abs(-3)
            Debug.Print Int(-1.5)
            Debug.Print Fix(-1.5)
            """, "-1\n3\n-2\n-1"),
        C("ChooseSwitch", """
            Debug.Print Choose(2, "a", "b", "c")
            Debug.Print Switch(False, "x", True, "y")
            Debug.Print IIf(1 > 2, "big", "small")
            """, "b\ny\nsmall"),
        C("IsEmptyVariant", """
            Dim v As Variant
            Debug.Print IsEmpty(v)
            v = 5
            Debug.Print IsEmpty(v)
            Debug.Print IsNumeric("42")
            Debug.Print IsArray(v)
            """, "True\nFalse\nTrue\nFalse"),
        Full("EnumExplicit", """
            Option Explicit
            Public Enum Color
                Red = 1
                Green = 5
                Blue
            End Enum
            Public Sub Main()
                Debug.Print Red
                Debug.Print Green
                Debug.Print Blue
                Debug.Print Color.Blue
            End Sub
            """, "1\n5\n6\n6"),
        Full("UdtCopy", """
            Option Explicit
            Private Type Point
                X As Long
                Y As Long
            End Type
            Public Sub Main()
                Dim a As Point
                Dim b As Point
                a.X = 1
                a.Y = 2
                b = a
                b.X = 9
                Debug.Print a.X & ":" & b.X
            End Sub
            """, "1:9"),
        Full("ByRefArrayElement", """
            Option Explicit
            Public Sub Main()
                Dim a(1 To 3) As Long
                a(2) = 10
                Bump a(2)
                Debug.Print a(2)
            End Sub
            Private Sub Bump(ByRef n As Long)
                n = n + 1
            End Sub
            """, "11"),
        Full("RecursionFib", """
            Option Explicit
            Public Sub Main()
                Debug.Print Fib(10)
            End Sub
            Private Function Fib(ByVal n As Long) As Long
                If n < 2 Then
                    Fib = n
                Else
                    Fib = Fib(n - 1) + Fib(n - 2)
                End If
            End Function
            """, "55"),
        C("BinaryStringCompare", """
            Debug.Print "a" < "B"
            Debug.Print "B" < "a"
            """, "False\nTrue"),
        C("NegativeDivMod", """
            Debug.Print -7 \ 2
            Debug.Print -7 Mod 2
            Debug.Print 2 ^ 10
            """, "-3\n-1\n1024"),
        C("BitwiseOps", """
            Debug.Print 6 And 3
            Debug.Print 6 Or 3
            Debug.Print 6 Xor 3
            Debug.Print Not 0
            """, "2\n7\n5\n-1"),
        C("ConstDecl2", """
            Const Factor As Long = 6
            Debug.Print Factor * 7
            """, "42"),
        C("ExitForDo", """
            Dim i As Long
            Dim total As Long
            For i = 1 To 100
                If i > 4 Then Exit For
                total = total + i
            Next
            Debug.Print total
            Do
                i = i + 1
                If i > 6 Then Exit Do
            Loop
            Debug.Print i
            """, "10\n7"),
        C("SelectCaseRanges", """
            Dim n As Long
            n = 7
            Select Case n
                Case 1 To 5
                    Debug.Print "low"
                Case 6 To 10
                    Debug.Print "mid"
                Case Else
                    Debug.Print "high"
            End Select
            """, "mid"),
    };
}
