VERSION 5.00
Object = "{F9043C85-F6F2-101A-A3C9-08002B2F8F29}#1.2#0"; "COMDLG32.OCX"
Begin VB.Form Form1
   Caption         =   "CommonDialog (MuseVB shim)"
   ClientHeight    =   3600
   ClientLeft      =   0
   ClientTop       =   0
   ClientWidth     =   7200
   Begin VB.CommandButton cmdOpen
      Caption         =   "Open..."
      Height          =   420
      Left            =   120
      Top             =   120
      Width           =   1600
   End
   Begin VB.CommandButton cmdColor
      Caption         =   "Color..."
      Height          =   420
      Left            =   1880
      Top             =   120
      Width           =   1600
   End
   Begin VB.CommandButton cmdFont
      Caption         =   "Font..."
      Height          =   420
      Left            =   3640
      Top             =   120
      Width           =   1600
   End
   Begin VB.CommandButton cmdPrint
      Caption         =   "Print..."
      Height          =   420
      Left            =   5400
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
   Begin MSComDlg.CommonDialog CommonDialog1
      CancelError     =   -1  'True
      Left            =   120
      Top             =   1200
      _ExtentX        =   847
      _ExtentY        =   847
      _Version        =   393216
   End
End
Attribute VB_Name = "Form1"
Option Explicit

' MSComDlg.CommonDialog is a MuseVB built-in shim: the COMDLG32.OCX
' reference above is preserved for VB6 round-trip, but no OCX file,
' registration or 32-bit process is needed at runtime.

Private Sub cmdOpen_Click()
    On Error GoTo Cancelled
    CommonDialog1.DialogTitle = "Open text file"
    CommonDialog1.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*"
    CommonDialog1.FilterIndex = 1
    CommonDialog1.DefaultExt = "txt"
    CommonDialog1.Flags = cdlOFNFileMustExist Or cdlOFNPathMustExist
    CommonDialog1.ShowOpen
    lblStatus.Caption = CommonDialog1.FileName & _
                        " (" & CommonDialog1.FileTitle & ")"
    Exit Sub
Cancelled:
    If Err.Number = cdlCancel Then
        lblStatus.Caption = "Open cancelled"
    Else
        lblStatus.Caption = "Error " & Err.Number & ": " & Err.Description
    End If
End Sub

Private Sub cmdColor_Click()
    On Error GoTo Cancelled
    CommonDialog1.Flags = cdlCCFullOpen Or cdlCCRGBInit
    CommonDialog1.ShowColor
    Form1.BackColor = CommonDialog1.Color
    Exit Sub
Cancelled:
    lblStatus.Caption = "Color cancelled"
End Sub

Private Sub cmdFont_Click()
    On Error GoTo Cancelled
    CommonDialog1.Flags = cdlCFBoth Or cdlCFEffects
    CommonDialog1.ShowFont
    lblStatus.Caption = CommonDialog1.FontName & " " & _
                        CommonDialog1.FontSize
    Exit Sub
Cancelled:
    lblStatus.Caption = "Font cancelled"
End Sub

Private Sub cmdPrint_Click()
    On Error GoTo Cancelled
    CommonDialog1.Copies = 1
    CommonDialog1.FromPage = 1
    CommonDialog1.ToPage = 1
    CommonDialog1.ShowPrinter
    lblStatus.Caption = "Copies: " & CommonDialog1.Copies
    Exit Sub
Cancelled:
    lblStatus.Caption = "Print cancelled"
End Sub
