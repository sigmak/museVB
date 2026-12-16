Attribute VB_Name = "Hello"
Option Explicit

Public Function Greet(ByVal name As String) As String
    Greet = "안녕하세요, " & UCase(Trim(name)) & "님!"
End Function

Public Sub Main()
    Dim i As Long
    For i = 1 To 3
        Debug.Print Greet(" musevb ") & " " & i
    Next
    MsgBox "완료"
End Sub
