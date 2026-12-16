# 11-Database — ADO (ADODB) MS-SQL sample

VB6-style ADO against MS-SQL, no reference needed. This sample
uses the Data toolbox components placed on the form at design
time (component tray, below the form in the designer):

- `Connection1` (`MuseVB.AdoConnection`): `ConnectionString`,
  `Provider`, `ConnectionTimeout`, `CursorLocation` set in the
  Object Inspector (the connection-string builder edits
  `ConnectionString`). Code: `Connection1.Open`,
  `Connection1_ConnectComplete` event.
- `Recordset1` (`MuseVB.AdoRecordset`): `Source` (the SELECT),
  `ActiveConnection = Connection1`, `CursorType = 3`
  (adOpenStatic), `LockType = 3` (adLockOptimistic) at design
  time. Code: `Recordset1.Open` (no arguments),
  `Recordset1.Fields.Item("au_lname").Value`,
  `Recordset1.RecordCount`, `Recordset1.AddNew` / `Update` /
  `Requery`, `Recordset1_MoveComplete` event.
- `DataGrid1.DataSource = Recordset1` at design time: the grid
  binds automatically when the recordset opens (snapshot
  binding; grid edits do not write back).
- `MuseVB.AdoCommand` (`CommandText` / `CommandType` /
  `ActiveConnection`) is in the same toolbox group; this sample
  does not place one.

The same ADO objects can also be declared in code with no
components: `Dim cn As New ADODB.Connection`,
`rs.Open sql, cn, adOpenStatic, adLockOptimistic`,
`Set DataGrid1.DataSource = rs`.

Edit the connection string in the form (or in Connection1's
properties), then Open. Needs a reachable MS-SQL Server with
the `pubs` sample database (or change Recordset1's `Source`
to your own table). Connection strings are translated to
Microsoft.Data.SqlClient (`Provider=SQLOLEDB` dropped,
`Integrated Security=SSPI` supported). When ADO is used —
components or ADODB variables — Make adds the
Microsoft.Data.SqlClient NuGet package to the publish project
automatically, so its dlls land in `bin/` (+~7.8MB);
non-database programs are unaffected. See compiler/README.md
(ADO section) and WINDOWS-CHECKLIST.md.
