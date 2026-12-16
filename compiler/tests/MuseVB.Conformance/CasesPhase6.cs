using MuseVB.Compiler;

// Phase 6 conformance cases (2026-12-14 ERP-idiom audit): common
// real-world VB6 syntax/idioms a 2000s Korean ERP codebase plausibly
// contains, probed as a class (pattern) rather than per project.
// Expected values are VB6 semantics; intentional differences are
// noted in CONFORMANCE-COVERAGE.md.
public static partial class Cases
{
    public static readonly List<Case> Phase6 = new()
    {
        C("MidStatementAssign", """
            Dim s As String
            s = "abcdef"
            Mid(s, 2, 3) = "XYZ"
            Debug.Print s
            Mid$(s, 1) = "z"
            Debug.Print s
            s = "abc"
            Mid(s, 2, 5) = "XYZW"
            Debug.Print s & "|" & Len(s)
            """, "aXYZef\nzXYZef\naXY|3"),

        C("LSetRSetString", """
            Dim s As String
            s = "ab"
            LSet s = "xyz"
            Debug.Print "[" & s & "]"
            s = "abcd"
            RSet s = "xy"
            Debug.Print "[" & s & "]"
            LSet s = "z"
            Debug.Print "[" & s & "]"
            """, "[xy]\n[  xy]\n[z   ]"),

        Full("LSetUdtCopy", """
            Option Explicit
            Public Type TRec
                X As Long
                S As String * 4
            End Type
            Public Sub Main()
                Dim a As TRec, b As TRec
                a.X = 5
                a.S = "hi"
                LSet b = a
                Debug.Print b.X & "|" & Trim(b.S)
            End Sub
            """, "5|hi"),

        Full("IsMissingOptionalVariant", """
            Option Explicit
            Public Sub Main()
                Debug.Print F()
                Debug.Print F(7)
                Debug.Print F(Empty)
                Debug.Print G()
                Debug.Print G(9)
            End Sub
            Private Function F(Optional v As Variant) As String
                If IsMissing(v) Then F = "missing" Else F = "got"
            End Function
            Private Function G(Optional v As Variant = 3) As String
                G = IsMissing(v) & ":" & v
            End Function
            """, "missing\ngot\ngot\nFalse:3\nFalse:9"),

        Full("OptionalByRefOmitted", """
            Option Explicit
            Public Sub Main()
                Debug.Print F()
                Dim n As Long
                n = 5
                Debug.Print F(n)
                Debug.Print n
            End Sub
            Private Function F(Optional ByRef n As Long = 3) As Long
                n = n * 2
                F = n
            End Function
            """, "6\n10\n10"),

        Full("NamedArguments", """
            Option Explicit
            Public Sub Main()
                Debug.Print Foo(y:=2, x:=1)
                Debug.Print Foo(1, y:=5)
                Debug.Print Format(Expression:=1.5, Format:="0.00")
                Bar z:=9
            End Sub
            Private Function Foo(x As Long, y As Long) As Long
                Foo = x * 10 + y
            End Function
            Private Sub Bar(Optional z As Long = 0)
                Debug.Print z
            End Sub
            """, "12\n15\n1.50\n9"),

        new Case("NamedThenPositionalCompileError", """
            Option Explicit
            Public Sub Main()
                Debug.Print Foo(x:=1, 2)
            End Sub
            Private Function Foo(x As Long, y As Long) As Long
                Foo = x + y
            End Function
            """, "", ExpectCompileError: "Positional argument after named"),

        C("TypeSuffixes", """
            Dim a%, b&, c$, d!, e#, f@
            a% = 3
            b& = 40000
            c$ = "x"
            d! = 1.5
            e# = 2.5
            f@ = 3.5
            Debug.Print a% & "," & b& & "," & c$ & "," & d! & "," & e# & "," & f@
            Debug.Print VarType(a) & "," & VarType(b) & "," & VarType(c)
            Debug.Print VarType(1%) & "," & VarType(1&) & "," & VarType(1.5!) & "," & VarType(1.5#) & "," & VarType(1.5@)
            Debug.Print Left$("hello", 2) & Right$("hello", 2) & Mid$("hello", 2, 2)
            """, "3,40000,x,1.5,2.5,3.5\n2,3,8\n2,3,4,5,6\nheloel"),

        C("LiteralTyping", """
            Debug.Print &HFF & "," & &HFFFF & "," & VarType(&HFFFF)
            Debug.Print &O17 & "," & &H10000 & "," & &HFFFFFFFF
            Debug.Print 1D2 & "," & 1.5E2
            Dim v As Variant
            v = 5
            Debug.Print VarType(v)
            v = 40000
            Debug.Print VarType(v)
            Debug.Print #12:00:00 PM#
            Debug.Print Hour(#3:30 PM#)
            """, "255,-1,2\n15,65536,-1\n100,150\n2\n3\n1899-12-30 12:00:00\n15"),

        C("GoSubReturn", """
            Dim a As Long
            a = 1
            GoSub Inc
            GoSub Inc
            Debug.Print a
            Dim n As Long
            n = 2
            On n GoSub One, Two
            Debug.Print a
            Exit Sub
            Inc:
                a = a + 10
                Return
            One:
                a = a + 100
                Return
            Two:
                a = a + 200
                Return
            """, "21\n221"),

        C("OnGoToLabelsSameLine", """
            Dim n As Long
            n = 2
            On n GoTo One, Two, Three
            Debug.Print "none"
            Exit Sub
            One: Debug.Print "one": Exit Sub
            Two: Debug.Print "two": Exit Sub
            Three: Debug.Print "three"
            """, "two"),

        C("LabelColonSpace", """
            Dim a As Long
            GoTo Done
            a = 99
            Done: a = 3
            Debug.Print a
            """, "3"),

        C("LineNumbers", """
            Dim i As Long
            10 i = i + 1
            If i < 3 Then GoTo 10
            Debug.Print i
            GoTo 100
            Debug.Print "skip"
            100 Debug.Print "hit"
            """, "3\nhit"),

        Full("StaticLocalAndProc", """
            Option Explicit
            Public Sub Main()
                Debug.Print Counter()
                Debug.Print Counter()
                Debug.Print Counter()
                Debug.Print F()
                Debug.Print F()
            End Sub
            Private Function Counter() As Long
                Static n As Long
                n = n + 1
                Counter = n
            End Function
            Private Static Function F() As Long
                Dim n As Long
                n = n + 1
                F = n
            End Function
            """, "1\n2\n3\n1\n2"),

        C("FixedLengthString", """
            Dim s As String * 5
            Debug.Print "[" & s & "]"
            s = "abcdefgh"
            Debug.Print "[" & s & "]" & Len(s)
            s = "ab"
            Debug.Print "[" & s & "]"
            """, "[     ]\n[abcde]5\n[ab   ]"),

        Full("LenUdtAndLenB", """
            Option Explicit
            Public Type TRec
                X As Long
                S As String * 10
                D As Double
            End Type
            Public Sub Main()
                Dim r As TRec
                Debug.Print Len(r) & "," & LenB(r)
                Debug.Print LenB("abc")
            End Sub
            """, "22,22\n6"),

        C("ErrorStatementAndFunction", """
            On Error Resume Next
            Error 53
            Debug.Print Err.Number & "," & Err.Description
            Debug.Print Error$(53)
            Debug.Print Error(5)
            """, "53,File not found\nFile not found\nInvalid procedure call or argument"),

        C("ReDimPreserveMultiDim", """
            Dim a() As Long
            ReDim a(1 To 2, 1 To 3)
            a(2, 3) = 99
            ReDim Preserve a(1 To 2, 1 To 5)
            Debug.Print a(2, 3) & "," & UBound(a, 2) & "," & LBound(a, 1)
            On Error Resume Next
            ReDim Preserve a(1 To 3, 1 To 5)
            Debug.Print Err.Number
            """, "99,5,1\n9"),

        T("RandomFilePutGet", """
            Dim f As Integer
            f = FreeFile
            Open "t.dat" For Random As #f Len = 10
            Put #f, 2, "hello"
            Dim s As String * 10
            Get #f, 2, s
            Debug.Print Trim(s) & "," & LOF(f) & "," & Seek(f)
            Close #f
            """, "hello,20,3"),

        new Case("RandomFileUdt", """
            Option Explicit
            Public Type TRec
                X As Long
                S As String * 6
                D As Double
            End Type
            Public Sub Main()
                Dim a As TRec, b As TRec
                a.X = 42
                a.S = "abc"
                a.D = 1.5
                Open "r.dat" For Random As #1 Len = 18
                Put #1, 3, a
                Get #1, 3, b
                Close #1
                Debug.Print b.X & "|" & Trim(b.S) & "|" & b.D
            End Sub
            """, "42|abc|1.5", TempDir: true),

        T("BinaryFileSeek", """
            Dim f As Integer
            f = FreeFile
            Open "b.dat" For Binary As #f
            Put #f, , "ABC"
            Seek #f, 2
            Dim s As String * 2
            Get #f, , s
            Debug.Print s & "," & Seek(f) & "," & EOF(f) & "," & LOF(f)
            Close #f
            """, "BC,4,True,3"),

        T("PrintTabSpcZones", """
            Open "z.txt" For Output As #1: Print #1, "a"; "b", "c": Close #1
            Open "z.txt" For Input As #1
            Dim s As String
            Line Input #1, s
            Debug.Print "[" & s & "]"
            Close #1
            Open "z.txt" For Output As #1
            Print #1, Tab(5); "x"; Spc(3); "y"
            Close #1
            Open "z.txt" For Input As #1
            Line Input #1, s
            Debug.Print "[" & s & "]"
            Close #1
            """, "[ab            c]\n[    x   y]"),

        T("WriteReadDateBoolean", """
            Open "w.txt" For Output As #1
            Write #1, "x,y", 42, True, #2021-01-29#
            Close #1
            Open "w.txt" For Input As #1
            Dim s As String, n As Long, b As Boolean, d As Date
            Input #1, s, n, b, d
            Debug.Print s & "," & n & "," & b & "," & Year(d)
            Close #1
            """, "x,y,42,True,2021"),

        T("DirAndFileStatements", """
            Open "x1.txt" For Output As #1: Print #1, "a": Close #1
            Debug.Print Dir("x*.txt")
            Debug.Print Dir()
            Debug.Print Dir("nope*.zzz") = ""
            Debug.Print FileLen("x1.txt")
            Name "x1.txt" As "y1.txt"
            Debug.Print Dir("y1.txt")
            FileCopy "y1.txt", "z1.txt"
            Kill "y1.txt"
            Kill "z1.txt"
            MkDir "sub1"
            Debug.Print Dir("sub1", vbDirectory)
            RmDir "sub1"
            Debug.Print Len(CurDir) > 0
            """, "x1.txt\n\nTrue\n3\ny1.txt\nsub1\nTrue"),

        Full("DeclareCompileOnly", """
            Option Explicit
            Private Declare Function GetTickCount Lib "kernel32" () As Long
            Private Declare Function MessageBox Lib "user32" Alias "MessageBoxA" (ByVal h As Long, ByVal t As String, ByVal c As String, ByVal u As Long) As Long
            Private Declare Function SendMessage Lib "user32" Alias "SendMessageA" (ByVal hwnd As Long, ByVal msg As Long, ByVal wParam As Long, lParam As Any) As Long
            Private Declare Function GetPrivateProfileString Lib "kernel32" Alias "GetPrivateProfileStringA" (ByVal app As String, ByVal key As String, ByVal def As String, ByVal ret As String, ByVal size As Long, ByVal file As String) As Long
            Public Sub Main()
                Debug.Print "hi"
            End Sub
            """, "hi"),

        C("CollectionBasic", """
            Dim c As New Collection
            c.Add "a", "k1"
            c.Add "b"
            Dim v As Variant
            For Each v In c
                Debug.Print v
            Next
            Debug.Print c.Count & "," & c("k1") & "," & c.Item(2)
            c("k1") = "z"
            Debug.Print c("k1")
            c.Remove 1
            Debug.Print c.Count & "," & c(1)
            """, "a\nb\n2,a,b\nz\n1,b"),

        P("DefaultPropertyIndexed", """
            Option Explicit
            Public Sub Main()
                Dim c As New CBag
                c.Item(1) = 10
                c(2) = 20
                Debug.Print c.Item(1) + c(2)
            End Sub
            """,
            new() { Cls("CBag", """
                Option Explicit
                Private m(10) As Long
                Public Property Get Item(ByVal i As Long) As Long
                Attribute Item.VB_UserMemId = 0
                    Item = m(i)
                End Property
                Public Property Let Item(ByVal i As Long, ByVal v As Long)
                    m(i) = v
                End Property
                Friend Sub Helper()
                    m(0) = 1
                End Sub
                """) },
            "30"),

        P("DefaultPropertyValue", """
            Option Explicit
            Public Sub Main()
                Dim c As New CBox
                c = "hello"
                Debug.Print c
                Debug.Print c & "!"
                Dim s As String
                s = c
                Debug.Print s
            End Sub
            """,
            new() { Cls("CBox", """
                Option Explicit
                Private m As String
                Public Property Get Value() As String
                Attribute Value.VB_UserMemId = 0
                    Value = m
                End Property
                Public Property Let Value(ByVal v As String)
                    m = v
                End Property
                """) },
            "hello\nhello!\nhello"),

        Full("DefIntModule", """
            Option Explicit
            DefInt A-Z
            Public Sub Main()
                Dim a, b As Long
                a = 5
                Debug.Print VarType(a) & "," & VarType(b)
                On Error Resume Next
                a = 40000
                Debug.Print Err.Number
            End Sub
            """, "2,3\n6"),

        Full("ParenthesizedArgByVal", """
            Option Explicit
            Public Sub Main()
                Dim x As Long
                x = 1
                Inc (x)
                Debug.Print x
                Inc x
                Debug.Print x
            End Sub
            Private Sub Inc(ByRef n As Long)
                n = n + 1
            End Sub
            """, "1\n2"),

        C("PartitionFilterWeekdayName", """
            Debug.Print Partition(35, 0, 100, 10)
            Debug.Print Filter(Array("apple", "banana", "apricot"), "ap")(1)
            Debug.Print WeekdayName(2) & "," & MonthName(1)
            Debug.Print IsError(CVErr(5)) & "," & VarType(CVErr(5))
            """, " 30: 39\napricot\nMonday,January\nTrue,10"),

        C("SelectCaseNull", """
            Dim v As Variant
            v = Null
            Select Case v
                Case 1: Debug.Print "one"
                Case Null: Debug.Print "nullcase"
                Case Else: Debug.Print "else"
            End Select
            Select Case 5
                Case Null: Debug.Print "nullcase"
                Case 5: Debug.Print "five"
            End Select
            """, "else\nfive"),

        C("LikeCharlistEdge", """
            Debug.Print "b" Like "[a-c]"
            Debug.Print "d" Like "[!a-c]"
            Debug.Print "-" Like "[-a]"
            Debug.Print "]" Like "[]]"
            Debug.Print "5" Like "[0-9]"
            """, "True\nTrue\nTrue\nTrue\nTrue"),

        C("AppAndClipboard", """
            Debug.Print Len(App.Path) > 0
            Clipboard.SetText "hello"
            Debug.Print Clipboard.GetText()
            Clipboard.Clear
            Debug.Print Clipboard.GetText() = ""
            Debug.Print Timer >= 0
            DoEvents
            Debug.Print "ok"
            """, "True\nhello\nTrue\nTrue\nok"),

        C("SettingsRoundTrip", """
            SaveSetting "MyApp", "Sec", "Key", "Val"
            Debug.Print GetSetting("MyApp", "Sec", "Key", "def")
            Debug.Print GetSetting("MyApp", "Sec", "Nope", "def")
            DeleteSetting "MyApp", "Sec", "Key"
            Debug.Print GetSetting("MyApp", "Sec", "Key", "def")
            """, "Val\ndef\ndef"),

        C("TypeOfVbTypes", """
            Dim v As Variant
            v = 5
            Debug.Print TypeOf v Is Integer
            Debug.Print TypeOf v Is String
            Dim c As New Collection
            Debug.Print TypeOf c Is Collection
            """, "True\nFalse\nTrue"),
    };
}
