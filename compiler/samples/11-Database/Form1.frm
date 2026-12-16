VERSION 5.00
Begin VB.Form Form1
   Caption         =   "ADO Database (MS-SQL)"
   ClientHeight    =   5200
   ClientLeft      =   0
   ClientTop       =   0
   ClientWidth     =   8200
   Begin VB.TextBox txtConnection
      Height          =   360
      Left            =   120
      Text            =   "Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;Integrated Security=SSPI"
      Top             =   120
      Width           =   7960
   End
   Begin VB.CommandButton cmdOpen
      Caption         =   "Open"
      Height          =   420
      Left            =   120
      Top             =   600
      Width           =   1600
   End
   Begin VB.CommandButton cmdAdd
      Caption         =   "AddNew"
      Height          =   420
      Left            =   1880
      Top             =   600
      Width           =   1600
   End
   Begin VB.DataGrid DataGrid1
      Caption         =   "authors"
      DataSource      =   "Recordset1"
      Height          =   3200
      Left            =   120
      Top             =   1200
      Width           =   7960
   End
   Begin VB.Label lblStatus
      Caption         =   "Not connected"
      Height          =   300
      Left            =   120
      Top             =   4560
      Width           =   7960
   End
   Begin MuseVB.AdoConnection Connection1
      ConnectionString=   "Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;Integrated Security=SSPI"
      ConnectionTimeout=   15
      CursorLocation  =   3  'adUseClient
      Left            =   120
      Provider        =   "SQLOLEDB"
      Top             =   4920
   End
   Begin MuseVB.AdoRecordset Recordset1
      ActiveConnection=   "Connection1"
      CursorLocation  =   3  'adUseClient
      CursorType      =   3  'adOpenStatic
      Left            =   1880
      LockType        =   3  'adLockOptimistic
      Source          =   "SELECT au_id, au_lname, au_fname, city FROM authors"
      Top             =   4920
   End
End
Attribute VB_Name = "Form1"
Option Explicit

' Data toolbox components: Connection1/Recordset1 live in the
' component tray; their ConnectionString/Source/CursorType and
' the ActiveConnection/DataSource links are set at design time
' (Object Inspector), so the code only opens and edits.

Private Sub cmdOpen_Click()
    On Error GoTo Failed
    If Recordset1.State <> 0 Then Recordset1.Close
    If Connection1.State <> 0 Then Connection1.Close
    ' Design-time ConnectionString, unless edited above.
    Connection1.ConnectionString = txtConnection.Text
    Connection1.Open
    Recordset1.Open
    ' DataGrid1.DataSource = Recordset1 was wired at design
    ' time; the grid binds when the recordset opens.
    lblStatus.Caption = Recordset1.RecordCount & " record(s)"
    Exit Sub
Failed:
    lblStatus.Caption = "Error " & Err.Number & ": " & Err.Description
End Sub

Private Sub cmdAdd_Click()
    On Error GoTo Failed
    If Recordset1.State = 0 Then Exit Sub
    Recordset1.AddNew
    Recordset1.Fields("au_id").Value = "999-99-9999"
    Recordset1.Fields("au_lname").Value = "Newman"
    Recordset1.Fields("au_fname").Value = "Paul"
    Recordset1.Fields("city").Value = "Seoul"
    Recordset1.Update
    Recordset1.Requery
    lblStatus.Caption = Recordset1.RecordCount & " record(s)"
    Exit Sub
Failed:
    lblStatus.Caption = "Error " & Err.Number & ": " & Err.Description
End Sub

Private Sub Connection1_ConnectComplete()
    lblStatus.Caption = "Connected"
End Sub

Private Sub Recordset1_MoveComplete()
    If Recordset1.State <> 0 And Not Recordset1.EOF Then
        lblStatus.Caption = "Record " & Recordset1.AbsolutePosition & _
                            " of " & Recordset1.RecordCount
    End If
End Sub
