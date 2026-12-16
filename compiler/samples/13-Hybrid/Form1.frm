VERSION 5.00
Begin VB.Form Form1
   Caption         =   "Hybrid H1 (VB6 + .NET types)"
   ClientHeight    =   3600
   ClientLeft      =   0
   ClientTop       =   0
   ClientWidth     =   7200
   Begin VB.CommandButton cmdRun
      Caption         =   "Run"
      Height          =   420
      Left            =   120
      Top             =   120
      Width           =   1600
   End
   Begin VB.Label lblStatus
      Caption         =   "Ready"
      Height          =   300
      Left            =   120
      Top             =   720
      Width           =   6960
   End
End
Attribute VB_Name = "Form1"
Option Explicit
Imports System.Collections.Generic
Imports System.IO

' Hybrid H1: VB6 form/code unchanged, .NET types declared directly.
' List(Of Long) is List<int> — Long keeps its VB6 32-bit meaning.

Private Sub cmdRun_Click()
    Dim names As New List(Of String)
    names.Add "철수"
    names.Add "영희"

    Dim scores As New Dictionary(Of String, Long)
    scores("철수") = 90
    scores("영희") = 95

    Dim total As Long
    Dim item As Variant
    For Each item In names
        total = total + scores(item)
    Next

    Dim filePath As String = Path.Combine(Path.GetTempPath(), "musevb-hybrid.txt")
    File.WriteAllText(filePath, "total=" & total)
    lblStatus.Caption = File.ReadAllText(filePath) & _
                        " (" & names.Count & " people)"
End Sub
