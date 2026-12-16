using MuseVB.Compiler;

// Hybrid H1 conformance cases (MuseVB-HYBRID-DESIGN.md §12): .NET
// types + Imports in VB6 code, with the no-change guarantee cases
// (contextual keywords, shadowing) alongside. Existing cases are
// untouched; these only add.
public static partial class Cases
{
    public static readonly List<Case> Hybrid = new()
    {
        Full("HybridListBasic", """
            Option Explicit
            Imports System.Collections.Generic

            Public Sub Main()
                Dim names As New List(Of String)
                names.Add "철수"
                names.Add "영희"
                Debug.Print names.Count
                Debug.Print names(0)
                Dim item As Variant
                For Each item In names
                    Debug.Print item
                Next
            End Sub
            """, "2\n철수\n철수\n영희"),

        Full("HybridDictionaryLong", """
            Option Explicit
            Imports System.Collections.Generic

            Public Sub Main()
                Dim map As New Dictionary(Of String, Long)
                map("a") = 3
                map("b") = 7
                Debug.Print map("a") + map("b")
                Debug.Print map.Count
                Dim v As Long
                Dim ok As Boolean
                ok = map.TryGetValue("b", v)
                Debug.Print ok
                Debug.Print v
                Debug.Print map.ContainsKey("c")
            End Sub
            """, "10\n2\nTrue\n7\nFalse"),

        Full("HybridNestedGeneric", """
            Option Explicit
            Imports System.Collections.Generic

            Public Sub Main()
                Dim grid As New List(Of List(Of Long))
                Dim row As New List(Of Long)
                row.Add 1
                row.Add 2
                grid.Add row
                Debug.Print grid(0)(1)
                Debug.Print grid.Count
            End Sub
            """, "2\n1"),

        new Case("HybridImportsStaticFile", """
            Option Explicit
            Imports System.IO

            Public Sub Main()
                File.WriteAllText("hybrid.txt", "hello hybrid")
                Debug.Print File.Exists("hybrid.txt")
                Debug.Print File.ReadAllText("hybrid.txt")
                Debug.Print Path.GetFileName("a/b/c.txt")
            End Sub
            """, "True\nhello hybrid\nc.txt", TempDir: true),

        Full("HybridFullNameNoImports", """
            Option Explicit

            Public Sub Main()
                Dim list As New System.Collections.Generic.List(Of String)
                list.Add "x"
                Debug.Print list.Count
                Debug.Print System.Math.Max(3, 7)
            End Sub
            """, "1\n7"),

        Full("HybridVariantHoldsDotNet", """
            Option Explicit
            Imports System.Collections.Generic

            Public Sub Main()
                Dim v As Variant
                Set v = New List(Of String)
                v.Add "담김"
                Debug.Print VarType(v)
                Debug.Print TypeOf v Is List(Of String)
                Dim list As List(Of String)
                Debug.Print list Is Nothing
                Set list = v
                Debug.Print list.Count
                Debug.Print list(0)
                On Error Resume Next
                Dim v2 As Variant
                v2 = Null
                Set list = v2
                Debug.Print Err.Number
            End Sub
            """, "9\nTrue\nTrue\n1\n담김\n94"),

        Full("HybridLongLongDecimal", """
            Option Explicit

            Public Sub Main()
                Dim big As LongLong = 9223372036854775807
                Debug.Print big - 1
                Dim d As Decimal = 1.5
                Debug.Print d + d
                Dim n As Long
                n = 2147483647
                Debug.Print n
            End Sub
            """, "9223372036854775806\n3.0\n2147483647"),

        Full("HybridParamReturn", """
            Option Explicit
            Imports System.Collections.Generic

            Public Function MakeList() As List(Of String)
                Dim list As New List(Of String)
                list.Add "하나"
                list.Add "둘"
                Set MakeList = list
            End Function

            Public Sub Show(list As List(Of String))
                Debug.Print list.Count
                Debug.Print list(1)
            End Sub

            Public Sub Main()
                Show MakeList()
            End Sub
            """, "2\n둘"),

        Full("HybridNewCtorArgs", """
            Option Explicit
            Imports System.Collections.Generic
            Imports System.Text

            Public Sub Main()
                Dim sb As New StringBuilder("hi")
                sb.Append "!"
                Debug.Print sb.ToString()
                Debug.Print sb.Length
                Dim list As New List(Of String)(10)
                Debug.Print list.Capacity
                Dim day As New System.DateTime(2026, 12, 14)
                Debug.Print day.Year
                Debug.Print day.AddDays(1).Day
            End Sub
            """, "hi!\n3\n10\n2026\n15"),

        // No-change guarantee: new keywords stay usable as
        // identifiers in existing-style code (§0-4).
        C("HybridContextualKeywords", """
            Dim Of As Long
            Dim Imports As Long
            Dim Try As Long
            Of = 5
            Imports = 6
            Try = Of + Imports
            Debug.Print Try
            """, "11"),

        // No-change guarantee: an existing project symbol shadows
        // the .NET type of the same name even with Imports (§4).
        new Case("HybridShadowing", """
            Option Explicit
            Imports System.IO

            Public Sub Main()
                Debug.Print File.ReadAllText("x")
            End Sub
            """, "module-file",
            Modules: new List<ModuleInput>
            {
                new("""
                    Option Explicit

                    Public Function ReadAllText(path As String) As String
                        ReadAllText = "module-file"
                    End Function
                    """, "File", ModuleKind.Standard),
            }),

        // Generic argument that is a project class module.
        new Case("HybridListOfClass", """
            Option Explicit
            Imports System.Collections.Generic

            Public Sub Main()
                Dim list As New List(Of Counter)
                Dim c As New Counter
                c.Value = 42
                list.Add c
                Debug.Print list.Count
                Debug.Print list(0).Value
            End Sub
            """, "1\n42",
            Modules: new List<ModuleInput>
            {
                new("""
                    Option Explicit
                    Public Value As Long
                    """, "Counter", ModuleKind.Class),
            }),

        C("HybridForEachArray", """
            Dim a(1 To 3) As Long
            a(1) = 10
            a(2) = 20
            a(3) = 30
            Dim v As Variant
            Dim total As Long
            For Each v In a
                total = total + v
            Next
            Debug.Print total
            For Each v In a
                If v = 20 Then Exit For
                Debug.Print v
            Next
            """, "60\n10"),

        new Case("HybridUnknownGenericError", """
            Option Explicit

            Public Sub Main()
                Dim x As New NoSuchList(Of String)
            End Sub
            """, "", ExpectCompileError: "Unknown generic type"),

        new Case("HybridUnknownTypeError", """
            Option Explicit

            Public Sub Main()
                Dim x As NoSuchType
            End Sub
            """, "", ExpectCompileError: "Unknown type"),
    };
}
