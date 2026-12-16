namespace MuseVB.Designer;

// ---------------------------------------------------------------------
// ADO connection-string model behind the Object Inspector's
// double-click builder dialog. Pure model (no UI types) so the
// parse/build round-trip is testable headless.
//
// Parse accepts the ADO spellings (Provider, Data Source/Server,
// Initial Catalog/Database, Integrated Security=SSPI/True,
// User ID/UID, Password/PWD); Build always emits the canonical ADO
// form, e.g.
//   Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;
//   Integrated Security=SSPI
// Empty parts are omitted; values containing ';' (or a quote /
// leading-trailing space) are double-quoted.
// ---------------------------------------------------------------------

/// <summary>Editable parts of an ADO connection string.</summary>
public sealed class ConnectionStringBuilder
{
    public string Server { get; set; } = "";
    public string Database { get; set; } = "";
    public bool IntegratedSecurity { get; set; }
    public string UserId { get; set; } = "";
    public string Password { get; set; } = "";
    public string Provider { get; set; } = "";

    /// <summary>Parse an ADO connection string into the model.
    /// Unknown keys are ignored (the builder edits the known
    /// parts; hand-typed strings keep working as plain text).</summary>
    public static ConnectionStringBuilder Parse(string? text)
    {
        var model = new ConnectionStringBuilder();
        if (string.IsNullOrWhiteSpace(text)) return model;
        foreach (var part in SplitParts(text))
        {
            var eq = part.IndexOf('=');
            if (eq < 0) continue;
            var key = part[..eq].Trim().ToLowerInvariant();
            var value = Unquote(part[(eq + 1)..].Trim());
            switch (key)
            {
                case "provider": model.Provider = value; break;
                case "data source" or "server" or "address" or
                     "addr" or "network address":
                    model.Server = value; break;
                case "initial catalog" or "database":
                    model.Database = value; break;
                case "integrated security" or "trusted_connection":
                    model.IntegratedSecurity = value.Equals("SSPI",
                            StringComparison.OrdinalIgnoreCase) ||
                        value.Equals("True",
                            StringComparison.OrdinalIgnoreCase) ||
                        value.Equals("Yes",
                            StringComparison.OrdinalIgnoreCase);
                    break;
                case "user id" or "uid" or "user":
                    model.UserId = value; break;
                case "password" or "pwd":
                    model.Password = value; break;
            }
        }
        return model;
    }

    /// <summary>Canonical ADO form; empty parts omitted. Integrated
    /// security wins over user/password (SSPI), matching ADO.</summary>
    public string Build()
    {
        var parts = new List<string>();
        void Add(string key, string value)
        {
            if (!string.IsNullOrEmpty(value))
                parts.Add(key + "=" + Quote(value));
        }
        Add("Provider", Provider.Trim());
        Add("Data Source", Server.Trim());
        Add("Initial Catalog", Database.Trim());
        if (IntegratedSecurity)
            parts.Add("Integrated Security=SSPI");
        else
        {
            Add("User ID", UserId.Trim());
            Add("Password", Password);
        }
        return string.Join(";", parts);
    }

    public override string ToString() => Build();

    // Split on ';' outside single/double quotes.
    private static IEnumerable<string> SplitParts(string text)
    {
        var start = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    // Doubled quote inside a quoted value = escape.
                    if (i + 1 < text.Length && text[i + 1] == quote)
                        i++;
                    else
                        quote = '\0';
                }
            }
            else if (c is '"' or '\'')
                quote = c;
            else if (c == ';')
            {
                yield return text[start..i];
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text[start..];
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') ||
             (value[0] == '\'' && value[^1] == '\'')))
        {
            var quote = value[0];
            return value[1..^1].Replace(
                new string(quote, 2), quote.ToString());
        }
        return value;
    }

    private static string Quote(string value) =>
        value.Contains(';') || value.Contains('"') ||
        value != value.Trim()
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
}
