using System.Globalization;
using Antlr4.Runtime;
using Antlr4.Runtime.Tree;

namespace MuseVB.Compiler;

/// <summary>
/// VB6 source -> AST, using the existing ANTLR grammar/parser from the
/// interpreter fork (generated files copied into Grammar/ so a
/// fresh clone builds standalone; the fork stays untouched).
/// Roadmap phases 1-2 subset; anything else raises CompileException
/// naming the unsupported construct.
/// </summary>
public static class VbParser
{
    public static ModuleAst ParseModule(string source, string moduleName,
        ModuleKind kindHint = ModuleKind.Standard)
    {
        // Phase 3: a .frm designer section is parsed by FrmParser into
        // the shared FrmDocument model; only the code section goes to
        // the ANTLR grammar (real-world designer properties such as
        // BeginProperty Font or Object= OCX refs are not code).
        FrmDocument? designer = null;
        if (FrmParser.HasDesignerSection(source))
        {
            designer = FrmParser.Parse(source);
            source = designer.Code;
            if (designer.Root.IsForm) kindHint = ModuleKind.Form;
        }
        source = RewriteLineNumbers(source);
        var lexer = new VB6Lexer(new AntlrInputStream(new StringReader(source)));
        var parser = new VB6Parser(new CommonTokenStream(lexer));
        var errors = new List<string>();
        lexer.RemoveErrorListeners();
        parser.RemoveErrorListeners();
        var listener = new ErrorCollector(errors, moduleName);
        lexer.AddErrorListener(listener);
        parser.AddErrorListener(listener);
        var tree = parser.startRule();
        if (errors.Count > 0)
            throw new CompileException("VB6 parse errors:\n" + string.Join("\n", errors));
        return new Builder(moduleName, kindHint, designer).Build(tree);
    }

    // VB6 line numbers ("100 Debug.Print x" / "GoTo 100", still found
    // in old ERP code) become ordinary labels. Erl is not tracked
    // (documented gap). Only a number at line start followed by a
    // letter-led statement is rewritten, so continuation lines and
    // Case values are untouched.
    private static string RewriteLineNumbers(string source)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = System.Text.RegularExpressions.Regex.Match(lines[i],
                @"^(\s*)(\d+)([ \t]+)(?=[A-Za-z])");
            if (m.Success && m.Groups[2].Value != "0")
                lines[i] = m.Groups[1].Value + "vbline" + m.Groups[2].Value +
                           ": " + lines[i][m.Length..];
            lines[i] = System.Text.RegularExpressions.Regex.Replace(lines[i],
                @"\b(GoTo|GoSub|Resume)([ \t]+)([1-9]\d*)\b",
                "$1$2vbline$3", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // "Done: a = 1" — a label colon followed by a space lexes
            // as the NEWLINE separator token, losing the label. A
            // line-initial identifier-colon is always a label in VB6
            // (Case clauses excluded), so drop the space.
            lines[i] = System.Text.RegularExpressions.Regex.Replace(lines[i],
                @"^(\s*)(?!Case\b)([A-Za-z][A-Za-z0-9_]*):[ \t]+(?=[A-Za-z])",
                "$1$2:", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        // Mid-line label definitions for referenced labels:
        // "a = 1: Done: b = 2".
        var referenced = new HashSet<string>(
            System.Text.RegularExpressions.Regex.Matches(source,
                    @"\b(?:GoTo|GoSub|Resume)[ \t]+([A-Za-z][A-Za-z0-9_]*)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value),
            StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Length; i++)
            foreach (var label in referenced)
                lines[i] = System.Text.RegularExpressions.Regex.Replace(
                    lines[i],
                    @"(?<![\w"".])(" + label + @"):[ \t]+(?=[A-Za-z])",
                    "$1:", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return string.Join("\n", lines);
    }

    // Errors are module-prefixed ("{module}: line {l}:{c} {msg}") so
    // the IDE error list can resolve each one to its source file
    // (MuseVB.Ide.BuildOutputParser parses exactly this shape).
    private sealed class ErrorCollector(List<string> errors, string moduleName)
        : BaseErrorListener, IAntlrErrorListener<int>
    {
        void IAntlrErrorListener<int>.SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol,
            int line, int charPositionInLine, string msg, RecognitionException e)
            => errors.Add($"{moduleName}: line {line}:{charPositionInLine} {msg}");

        public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol,
            int line, int charPositionInLine, string msg, RecognitionException e)
            => errors.Add($"{moduleName}: line {line}:{charPositionInLine} {msg}");
    }

    // ---- tree helpers --------------------------------------------------
    private static string Rule(IParseTree node) =>
        node.GetType().Name.Replace("Context", "");

    private static IEnumerable<IParseTree> Kids(IParseTree node)
    {
        for (var i = 0; i < node.ChildCount; i++)
            yield return node.GetChild(i);
    }

    private static IEnumerable<ParserRuleContext> RuleKids(IParseTree node) =>
        Kids(node).OfType<ParserRuleContext>();

    private static IEnumerable<ParserRuleContext> Descendants(IParseTree node)
    {
        foreach (var kid in RuleKids(node))
        {
            yield return kid;
            foreach (var d in Descendants(kid)) yield return d;
        }
    }

    private static bool HasToken(IParseTree node, string text) =>
        Kids(node).OfType<ITerminalNode>()
            .Any(t => string.Equals(t.GetText(), text, StringComparison.OrdinalIgnoreCase));

    // Visibility keywords (Public/Private/Global/WithEvents) sit
    // inside a Visibility child rule before the declaration body,
    // not as direct terminals. Search direct terminals plus the
    // terminals of leading child rules (stopping at the body block
    // or argument list, whose contents must not count).
    private static bool HasVisibility(IParseTree node, string text)
    {
        foreach (var kid in Kids(node))
        {
            if (kid is ITerminalNode t)
            {
                if (string.Equals(t.GetText(), text, StringComparison.OrdinalIgnoreCase))
                    return true;
                continue;
            }
            var rule = Rule(kid);
            if (rule is "Block" or "ArgList" or "AsTypeClause")
                continue;
            // Descendants() yields rule contexts only, never
            // terminals; the keyword is a direct terminal of the
            // Visibility child (or of a nested visibility rule).
            if (HasToken(kid, text)
                || RuleKids(kid).Any(g => HasToken(g, text)))
                return true;
        }
        return false;
    }

    private static string Ident(ParserRuleContext node) =>
        node.GetText().Trim('[', ']');

    private sealed class Builder(string moduleName, ModuleKind kindHint,
        FrmDocument? designer = null)
    {
        private readonly List<FieldDecl> _fields = new();
        private readonly List<ConstDecl> _consts = new();
        private readonly List<EnumDecl> _enums = new();
        private readonly List<TypeDecl> _types = new();
        private readonly List<ProcDecl> _procs = new();
        private readonly List<string> _implements = new();
        private readonly List<EventDecl> _events = new();
        private readonly List<(string, string)> _controls = new();
        private readonly List<string> _imports = new();
        private bool _optionCompareText;
        private readonly Dictionary<char, VbType> _defTypes = new();
        private int _optionBase;
        private string _name = moduleName;
        private ModuleKind _kind = kindHint;

        public ModuleAst Build(ParserRuleContext tree)
        {
            if (designer is not null)
            {
                _kind = ModuleKind.Form;
                _name = designer.Root.Name;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var control in designer.AllControls())
                    if (seen.Add(control.Name))
                        _controls.Add((control.Name, control.TypeName));
            }
            // Header: VERSION 1.0 CLASS marks a class module; a form's
            // control-properties block marks a form and declares controls.
            foreach (var header in Descendants(tree).Where(n => Rule(n) == "ModuleHeader"))
                if (HasToken(header, "CLASS")) _kind = ModuleKind.Class;
            foreach (var cp in Descendants(tree).Where(n => Rule(n) == "ControlProperties"))
            {
                var typeNode = RuleKids(cp).FirstOrDefault(n => Rule(n) == "Cp_ControlType");
                var idNode = RuleKids(cp).FirstOrDefault(n => Rule(n) == "Cp_ControlIdentifier");
                if (typeNode is null || idNode is null) continue;
                var controlType = typeNode.GetText();
                var controlName = Ident(idNode);
                if (controlType.EndsWith(".Form", StringComparison.OrdinalIgnoreCase) ||
                    controlType.Equals("VB.Form", StringComparison.OrdinalIgnoreCase))
                {
                    _kind = ModuleKind.Form;
                    _name = controlName;
                }
                else
                {
                    _controls.Add((controlName, controlType));
                }
            }
            // Attribute VB_Name = "X" names the module (class/form/bas).
            foreach (var attr in Descendants(tree).Where(n => Rule(n) == "AttributeStmt"))
            {
                var text = attr.GetText();
                var eq = text.IndexOf('=');
                if (eq > 0 && text[..eq].Contains("VB_Name", StringComparison.OrdinalIgnoreCase))
                {
                    var literal = text[(eq + 1)..].Trim().Trim('"');
                    if (literal.Length > 0 && _kind != ModuleKind.Form) _name = literal;
                }
            }
            foreach (var opt in Descendants(tree).Where(n => Rule(n) is "OptionCompareStmt" or "OptionBaseStmt"))
            {
                if (Rule(opt) == "OptionCompareStmt")
                    _optionCompareText = HasToken(opt, "TEXT");
                else if (int.TryParse(opt.GetText().Where(char.IsDigit).Aggregate("", (a, c) => a + c), out var b))
                    _optionBase = b;
            }

            foreach (var dt in Descendants(tree).Where(n => Rule(n) == "DeftypeStmt"))
                ParseDefType(dt);
            foreach (var el in Descendants(tree).Where(n => Rule(n) == "ModuleBodyElement"))
            {
                var child = RuleKids(el).FirstOrDefault();
                if (child is null) continue;
                switch (Rule(child))
                {
                    case "ImportsStmt":
                        _imports.Add(RuleKids(child)
                            .First(n => Rule(n) == "ComplexType").GetText());
                        break;
                    case "SubStmt": _procs.Add(ParseProc(child, ProcKind.Sub)); break;
                    case "FunctionStmt": _procs.Add(ParseProc(child, ProcKind.Function)); break;
                    case "PropertyGetStmt": _procs.Add(ParseProc(child, ProcKind.PropertyGet)); break;
                    case "PropertyLetStmt": _procs.Add(ParseProc(child, ProcKind.PropertyLet)); break;
                    case "PropertySetStmt": _procs.Add(ParseProc(child, ProcKind.PropertySet)); break;
                    case "EnumerationStmt": _enums.Add(ParseEnum(child)); break;
                    case "TypeStmt": _types.Add(ParseType(child)); break;
                    case "EventStmt": _events.Add(ParseEvent(child)); break;
                    case "ModuleBlock": ParseModuleBlock(child); break;
                    case "DeclareStmt": _procs.Add(ParseDeclare(child)); break;
                    case "DeftypeStmt": break; // applied in the pre-scan
                    case "ModuleOption": break;
                    case "OptionExplicitStmt": break;
                    default:
                        throw new CompileException(
                            $"Unsupported module element '{Rule(child)}': {child.GetText()[..Math.Min(60, child.GetText().Length)]}");
                }
            }
            return new ModuleAst(_name, _fields, _consts, _enums, _types, _procs,
                _kind, _implements, _events, _optionCompareText, _optionBase, _controls,
                designer, _imports);
        }

        private EventDecl ParseEvent(ParserRuleContext node)
        {
            var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
            var parms = new List<ParamDecl>();
            var argList = RuleKids(node).FirstOrDefault(n => Rule(n) == "ArgList");
            if (argList is not null)
                foreach (var arg in RuleKids(argList).Where(n => Rule(n) == "Arg"))
                    parms.Add(ParseParam(arg));
            return new EventDecl(name, parms);
        }

        private void ParseDefType(ParserRuleContext node)
        {
            var text = node.GetText();
            var type = text[..5].ToLowerInvariant() switch
            {
                "defbo" => VbType.Boolean, "defby" => VbType.Byte,
                "defin" => VbType.Integer, "defln" => VbType.Long,
                "defcu" => new VbType(VbTypeKind.Currency),
                "defsn" => VbType.Single, "defdb" => VbType.Double,
                "defde" => new VbType(VbTypeKind.Decimal),
                "defda" => VbType.Date, "defst" => VbType.String,
                "defob" => VbType.Object, _ => VbType.Variant,
            };
            foreach (var range in RuleKids(node).Where(n => Rule(n) == "Letterrange"))
            {
                var letters = range.GetText().Where(char.IsLetter).ToList();
                if (letters.Count == 1)
                    _defTypes[char.ToUpperInvariant(letters[0])] = type;
                else if (letters.Count >= 2)
                    for (var c = char.ToUpperInvariant(letters[0]);
                         c <= char.ToUpperInvariant(letters[1]); c++)
                        _defTypes[c] = type;
            }
        }

        private VbType DefTypeFor(string name) =>
            name.Length > 0 && _defTypes.TryGetValue(
                char.ToUpperInvariant(name[0]), out var t) ? t : VbType.Variant;

        private static VbType? TypeHintOf(ParserRuleContext node)
        {
            var hint = RuleKids(node).FirstOrDefault(n => Rule(n) == "TypeHint");
            return hint?.GetText() switch
            {
                "%" => VbType.Integer, "&" => VbType.Long,
                "$" => VbType.String, "!" => VbType.Single,
                "#" => VbType.Double,
                "@" => new VbType(VbTypeKind.Currency),
                _ => null,
            };
        }

        private ProcDecl ParseDeclare(ParserRuleContext node)
        {
            var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
            var isFunction = HasToken(node, "Function");
            var strings = Kids(node).OfType<ITerminalNode>()
                .Select(t => t.GetText())
                .Where(t => t.StartsWith('"')).ToList();
            var lib = strings[0].Trim('"');
            var alias = strings.Count > 1 ? strings[1].Trim('"') : null;
            var parms = new List<ParamDecl>();
            var argList = RuleKids(node).FirstOrDefault(n => Rule(n) == "ArgList");
            if (argList is not null)
                foreach (var arg in RuleKids(argList).Where(n => Rule(n) == "Arg"))
                    parms.Add(ParseParam(arg));
            var returnType = isFunction
                ? ParseAsType(node) ?? TypeHintOf(node) ?? DefTypeFor(name)
                : VbType.Void;
            return new ProcDecl(name, isFunction, returnType, parms,
                new List<Stmt>(), !HasVisibility(node, "Private"),
                isFunction ? ProcKind.Function : ProcKind.Sub,
                DeclareLib: lib, DeclareAlias: alias);
        }

        private void ParseModuleBlock(ParserRuleContext block)
        {
            foreach (var stmt in ParseBlock(block))
            {
                switch (stmt)
                {
                    case DimStmt dim: _fields.AddRange(dim.Decls); break;
                    case ConstStmt c: _consts.AddRange(c.Decls); break;
                    case ImplementsStmt impl: _implements.Add(impl.Name); break;
                    default:
                        throw new CompileException(
                            $"Only Dim/Const/Implements are allowed at module level, got {stmt.GetType().Name}");
                }
            }
        }

        private EnumDecl ParseEnum(ParserRuleContext node)
        {
            var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
            var members = new List<(string, Expr?)>();
            foreach (var m in RuleKids(node).Where(n => Rule(n) == "EnumerationStmt_Constant"))
            {
                var mName = Ident(RuleKids(m).First(n => Rule(n) == "AmbiguousIdentifier"));
                var val = RuleKids(m).FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                members.Add((mName, val is null ? null : ParseExpr(val)));
            }
            return new EnumDecl(name, members);
        }

        private TypeDecl ParseType(ParserRuleContext node)
        {
            var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
            var fields = new List<(string, VbType, List<(Expr?, Expr)>?)>();
            foreach (var el in RuleKids(node).Where(n => Rule(n) == "TypeStmt_Element"))
            {
                var fName = Ident(RuleKids(el).First(n => Rule(n) == "AmbiguousIdentifier"));
                var bounds = ParseBounds(el);
                fields.Add((fName, ParseAsType(el) ?? VbType.Variant, bounds));
            }
            return new TypeDecl(name, fields);
        }

        private ProcDecl ParseProc(ParserRuleContext node, ProcKind kind)
        {
            var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
            var isPublic = !HasVisibility(node, "Private");
            var isFunction = kind is ProcKind.Function or ProcKind.PropertyGet;
            var returnType = isFunction
                ? ParseAsType(node) ?? TypeHintOf(node) ?? DefTypeFor(name)
                : VbType.Void;
            var parms = new List<ParamDecl>();
            var argList = RuleKids(node).FirstOrDefault(n => Rule(n) == "ArgList");
            if (argList is not null)
                foreach (var arg in RuleKids(argList).Where(n => Rule(n) == "Arg"))
                    parms.Add(ParseParam(arg));
            var block = RuleKids(node).FirstOrDefault(n => Rule(n) == "Block");
            var body = block is null ? new List<Stmt>() : ParseBlock(block);
            var isDefault = block is not null && Descendants(block)
                .Where(n => Rule(n) == "AttributeStmt")
                .Any(a => a.GetText().Contains("VB_UserMemId",
                              StringComparison.OrdinalIgnoreCase) &&
                          a.GetText().TrimEnd().EndsWith("0"));
            return new ProcDecl(name, isFunction, returnType, parms, body, isPublic, kind,
                IsStaticProc: HasToken(node, "Static"), IsDefault: isDefault);
        }

        private ParamDecl ParseParam(ParserRuleContext arg)
        {
            var name = Ident(RuleKids(arg).First(n => Rule(n) == "AmbiguousIdentifier"));
            var optional = HasToken(arg, "Optional");
            var paramArray = HasToken(arg, "ParamArray");
            // VB6 default is ByRef; ParamArray is always ByVal-ish.
            var byRef = !paramArray && !HasToken(arg, "ByVal");
            var isArray = HasToken(arg, "(");
            var type = ParseAsType(arg) ?? TypeHintOf(arg) ?? DefTypeFor(name);
            Expr? def = null;
            var defNode = RuleKids(arg).FirstOrDefault(n => Rule(n) == "ArgDefaultValue");
            if (defNode is not null)
                def = ParseExpr(RuleKids(defNode).First(n => Rule(n).StartsWith("Vs")));
            return new ParamDecl(name, type, byRef, optional, def, paramArray, isArray);
        }

        // ---- types -----------------------------------------------------
        private VbType? ParseAsType(ParserRuleContext node)
        {
            var clause = RuleKids(node).FirstOrDefault(n => Rule(n) == "AsTypeClause");
            if (clause is null) return null;
            // 'As New' is handled by the caller (FieldDecl.AsNew).
            var typeNode = RuleKids(clause).FirstOrDefault(n => Rule(n) == "Type");
            var type = typeNode is null
                ? MapType(clause.GetText().Trim()) : ParseTypeNode(typeNode);
            // As String * n: fixed-length string (UDT fields, locals).
            var fieldLength = RuleKids(clause)
                .FirstOrDefault(n => Rule(n) == "FieldLength");
            if (fieldLength is not null && type.Kind == VbTypeKind.String)
            {
                var lenText = fieldLength.GetText().TrimStart('*').Trim();
                if (int.TryParse(lenText, out var len))
                    type = type with { FixedLength = len };
                else
                    throw new CompileException(
                        $"Fixed string length must be a number: {fieldLength.GetText()}");
            }
            return type;
        }

        // Hybrid H1 type syntax: base/complex name, optional generic
        // arguments (Of T, ...), optional array marker ().
        private VbType ParseTypeNode(ParserRuleContext typeNode)
        {
            var nameNode = RuleKids(typeNode).FirstOrDefault(
                n => Rule(n) is "BaseType" or "ComplexType");
            var text = (nameNode?.GetText() ?? typeNode.GetText()).Trim();
            List<VbType>? typeArgs = null;
            var generic = RuleKids(typeNode)
                .FirstOrDefault(n => Rule(n) == "GenericTypeArgs");
            if (generic is not null)
                typeArgs = RuleKids(generic).Where(n => Rule(n) == "Type")
                    .Select(ParseTypeNode).ToList();
            // Array marker: a trailing () after the name/generic args.
            var full = typeNode.GetText();
            var isArray = full.EndsWith("()") &&
                (generic is null || !full.EndsWith("))") ||
                 full[..^2].EndsWith(")"));
            if (generic is not null && full.EndsWith("()") &&
                !full.EndsWith("))"))
                isArray = true;
            if (generic is null && !full.EndsWith("()")) isArray = false;
            return MapType(text) with { IsArray = isArray, TypeArgs = typeArgs };
        }

        private VbType MapType(string text) => text.ToLowerInvariant() switch
        {
            "boolean" => VbType.Boolean,
            "byte" => VbType.Byte,
            "integer" => VbType.Integer,
            "long" => VbType.Long,
            "single" => VbType.Single,
            "double" => VbType.Double,
            "string" => VbType.String,
            "date" => VbType.Date,
            "currency" => new VbType(VbTypeKind.Currency),
            "longlong" => new VbType(VbTypeKind.LongLong),
            "decimal" => new VbType(VbTypeKind.Decimal),
            "variant" => VbType.Variant,
            "any" => new VbType(VbTypeKind.Variant, "Any"),
            "collection" => new VbType(VbTypeKind.UserType, "Collection"),
            "object" => new VbType(VbTypeKind.Object),
            _ => _enums.Any(e => string.Equals(e.Name, text, StringComparison.OrdinalIgnoreCase))
                    ? new VbType(VbTypeKind.EnumType, text)
                 : _types.Any(t => string.Equals(t.Name, text, StringComparison.OrdinalIgnoreCase))
                    ? new VbType(VbTypeKind.UserType, text)
                    : new VbType(VbTypeKind.UserType, text), // resolved later; error if unknown
        };

        private List<(Expr? Lower, Expr Upper)>? ParseBounds(ParserRuleContext node)
        {
            var subs = Descendants(node).FirstOrDefault(n => Rule(n) == "Subscripts");
            if (subs is null) return null;
            var bounds = new List<(Expr?, Expr)>();
            foreach (var sub in RuleKids(subs).Where(n => Rule(n) == "Subscript"))
            {
                var exprs = RuleKids(sub).Where(n => Rule(n).StartsWith("Vs")).ToList();
                if (exprs.Count == 2) bounds.Add((ParseExpr(exprs[0]), ParseExpr(exprs[1])));
                else if (exprs.Count == 1) bounds.Add((null, ParseExpr(exprs[0])));
                else throw new CompileException($"Bad array subscript: {sub.GetText()}");
            }
            return bounds;
        }

        private FieldDecl ParseVariableSub(ParserRuleContext sub, bool isPublic,
            bool withEvents = false, bool isStatic = false)
        {
            var name = Ident(RuleKids(sub).First(n => Rule(n) == "AmbiguousIdentifier"));
            var bounds = ParseBounds(sub);
            var type = ParseAsType(sub) ?? TypeHintOf(sub) ?? DefTypeFor(name);
            if (HasToken(sub, "(") && bounds is null)
                bounds = new List<(Expr?, Expr)>(); // Dim a() dynamic
            var asClause = RuleKids(sub).FirstOrDefault(n => Rule(n) == "AsTypeClause");
            var asNew = asClause is not null && HasToken(asClause, "New");
            // Hybrid H1 initializer: Dim x As T = <expr>. The value
            // statement is a direct child after the EQ terminal.
            Expr? initializer = null;
            var eqIndex = Kids(sub).ToList().FindIndex(
                k => k is ITerminalNode t && t.GetText() == "=");
            if (eqIndex >= 0)
            {
                var valueNode = Kids(sub).Skip(eqIndex + 1)
                    .OfType<ParserRuleContext>()
                    .FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                if (valueNode is not null) initializer = ParseExpr(valueNode);
            }
            // Hybrid H1: Dim x As New T(constructor args).
            if (initializer is null && asNew && asClause is not null)
            {
                var ctorArgs = ParseArgs(asClause);
                if (ctorArgs.Count > 0)
                    initializer = new NewExpr(type.Name ?? name, ctorArgs, type);
            }
            return new FieldDecl(name, type, bounds, isPublic, withEvents, asNew,
                initializer, isStatic);
        }

        // ---- statements --------------------------------------------------
        private List<Stmt> ParseBlock(ParserRuleContext block)
        {
            var stmts = new List<Stmt>();
            // LineLabel is a direct block element too (a label may
            // precede a statement on the same line: "Done:a = 1"),
            // not only a BlockStmt alternative.
            foreach (var bs in Descendants(block).Where(n =>
                         Rule(n) is "BlockStmt" or "LineLabel"))
            {
                // Only direct BlockStmt children of this block level:
                // nested blocks are handled by their own statement parsers.
                if (!IsDirectBlockStmt(block, bs)) continue;
                var child = Rule(bs) == "LineLabel"
                    ? bs
                    : RuleKids(bs).FirstOrDefault();
                if (child is not null) stmts.Add(ParseStmt(child));
            }
            return stmts;
        }

        private static bool IsDirectBlockStmt(ParserRuleContext block, ParserRuleContext bs)
        {
            // Walk: block -> blockStmt, or moduleBlock -> block -> blockStmt.
            // A BlockStmt nested inside If/For/etc. has a Block between.
            var parent = bs.Parent;
            return parent == block || (parent is not null && Rule(parent) == "Block" && parent.Parent == block)
                   || Rule(block) == "ModuleBlock";
        }

        private List<Stmt> ParseInnerBlock(ParserRuleContext node)
        {
            var block = RuleKids(node).FirstOrDefault(n => Rule(n) == "Block");
            return block is null ? new List<Stmt>() : ParseBlock(block);
        }

        private Stmt ParseStmt(ParserRuleContext node)
        {
            switch (Rule(node))
            {
                case "VariableStmt":
                {
                    var withEvents = HasVisibility(node, "WithEvents");
                    var isPublic = HasVisibility(node, "Public") || HasVisibility(node, "Global");
                    var isStatic = HasToken(node, "Static");
                    var decls = Descendants(node)
                        .Where(n => Rule(n) == "VariableSubStmt")
                        .Select(s => ParseVariableSub(s, isPublic, withEvents, isStatic)).ToList();
                    return new DimStmt(decls);
                }
                case "ConstStmt":
                {
                    var isPublic = HasVisibility(node, "Public") || HasVisibility(node, "Global");
                    var decls = RuleKids(node).Where(n => Rule(n) == "ConstSubStmt").Select(c =>
                    {
                        var cName = Ident(RuleKids(c).First(n => Rule(n) == "AmbiguousIdentifier"));
                        var val = ParseExpr(RuleKids(c).First(n => Rule(n).StartsWith("Vs")));
                        return new ConstDecl(cName,
                            ParseAsType(c) ?? TypeHintOf(c), val, isPublic);
                    }).ToList();
                    return new ConstStmt(decls);
                }
                case "LetStmt":
                {
                    var target = ParseExpr(RuleKids(node).First(n => Rule(n) == "ImplicitCallStmt_InStmt"));
                    var value = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                    if (HasToken(node, "+=")) value = new BinaryExpr("+", target, value);
                    if (HasToken(node, "-=")) value = new BinaryExpr("-", target, value);
                    return new AssignStmt(target, value);
                }
                case "BlockIfThenElse":
                case "InlineIfThenElse":
                    return ParseIf(node);
                case "SelectCaseStmt":
                    return ParseSelect(node);
                case "ForNextStmt":
                {
                    var varNode = RuleKids(node).First(n => Rule(n) == "ICS_S_VariableOrProcedureCall");
                    var varName = Ident(RuleKids(varNode).First(n => Rule(n) == "AmbiguousIdentifier"));
                    var exprs = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return new ForStmt(varName, ParseExpr(exprs[0]), ParseExpr(exprs[1]),
                        exprs.Count > 2 ? ParseExpr(exprs[2]) : null, ParseInnerBlock(node));
                }
                case "DoBlockLoop":
                case "DoWhileBlockLoop":
                case "DoBlockWhileLoop":
                {
                    var cond = RuleKids(node).FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                    var until = HasToken(node, "Until");
                    var isPre = Rule(node) == "DoWhileBlockLoop" ||
                                Kids(node).TakeWhile(k => Rule(k) != "Block")
                                    .Any(k => k.GetText().Equals("While", StringComparison.OrdinalIgnoreCase)
                                           || k.GetText().Equals("Until", StringComparison.OrdinalIgnoreCase));
                    return new DoStmt(
                        isPre && cond is not null ? ParseExpr(cond) : null, until,
                        !isPre && cond is not null ? ParseExpr(cond) : null, until,
                        ParseInnerBlock(node));
                }
                case "ForEachStmt":
                {
                    var varName = Ident(RuleKids(node)
                        .First(n => Rule(n) == "AmbiguousIdentifier"));
                    var coll = ParseExpr(RuleKids(node)
                        .First(n => Rule(n).StartsWith("Vs")));
                    return new ForEachStmt(varName, coll, ParseInnerBlock(node));
                }
                case "WhileWendStmt":
                {
                    var cond = RuleKids(node).First(n => Rule(n).StartsWith("Vs"));
                    return new WhileStmt(ParseExpr(cond), ParseInnerBlock(node));
                }
                case "ExitStmt":
                {
                    var text = node.GetText();
                    var what = text.Contains("For") ? "For"
                        : text.Contains("Do") ? "Do"
                        : text.Contains("Function") ? "Function"
                        : text.Contains("Property") ? "Property"
                        : text.Contains("Sub") ? "Sub"
                        : throw new CompileException($"Unsupported Exit: {text}");
                    return new ExitStmt(what);
                }
                case "RedimStmt":
                {
                    var sub = RuleKids(node).First(n => Rule(n) == "RedimSubStmt");
                    var target = ParseExpr(RuleKids(sub).First(n => Rule(n) == "ImplicitCallStmt_InStmt"));
                    if (target is not NameExpr nameExpr)
                        throw new CompileException("ReDim target must be an array variable in phase 1");
                    var bounds = ParseBounds(sub) ?? throw new CompileException("ReDim needs bounds");
                    return new ReDimStmt(nameExpr.Name, bounds, HasToken(node, "Preserve"));
                }
                case "ExplicitCallStmt":
                {
                    var inner = RuleKids(node).First();
                    if (Rule(inner) == "ECS_MemberProcedureCall")
                    {
                        // Call obj.Method(args) / Call DotNet.Call(...)
                        var targetNode = RuleKids(inner).FirstOrDefault(
                            n => Rule(n) == "ImplicitCallStmt_InStmt");
                        var memberName = Ident(RuleKids(inner).First(n => Rule(n) == "AmbiguousIdentifier"));
                        Expr target = targetNode is null
                            ? new MemberExpr(null, memberName)
                            : new MemberExpr(ParseExpr(targetNode), memberName);
                        return new CallStmt(new CallExpr(target, ParseArgs(inner)));
                    }
                    var name = Ident(RuleKids(inner).First(n => Rule(n) == "AmbiguousIdentifier"));
                    var args = ParseArgs(inner);
                    return new CallStmt(new CallExpr(new NameExpr(name), args));
                }
                case "ImplicitCallStmt_InBlock":
                    return ParseImplicitCall(node);
                case "EndStmt":
                    return new EndStmt();
                case "AttributeStmt":
                    return new DimStmt(new List<FieldDecl>()); // no-op
                case "LineLabel":
                    return new LabelStmt(Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier")));
                case "GoToStmt":
                    return new GoToStmt(Ident(RuleKids(node).First(n => Rule(n).StartsWith("Vs"))
                        .Pipe(v => Descendants(v).First(n => Rule(n) == "AmbiguousIdentifier"))));
                case "OnErrorStmt":
                {
                    if (HasToken(node, "Resume"))
                        return new OnErrorStmt(OnErrorMode.ResumeNext, null);
                    var target = RuleKids(node).First(n => Rule(n).StartsWith("Vs"));
                    var text = target.GetText();
                    if (text == "0") return new OnErrorStmt(OnErrorMode.GoToZero, null);
                    if (text is "-1" or "- 1") return new OnErrorStmt(OnErrorMode.GoToMinusOne, null);
                    var label = Ident(Descendants(target).First(n => Rule(n) == "AmbiguousIdentifier"));
                    return new OnErrorStmt(OnErrorMode.GoToLabel, label);
                }
                case "ResumeStmt":
                {
                    if (HasToken(node, "Next")) return new ResumeStmt(ResumeMode.Next, null);
                    var id = RuleKids(node).FirstOrDefault(n => Rule(n) == "AmbiguousIdentifier");
                    return id is null
                        ? new ResumeStmt(ResumeMode.Retry, null)
                        : new ResumeStmt(ResumeMode.Label, Ident(id));
                }
                case "ErrorStmt":
                    return new ErrorStmt(ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs"))));
                case "SetStmt":
                {
                    var target = ParseExpr(RuleKids(node).First(n => Rule(n) == "ImplicitCallStmt_InStmt"));
                    var value = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                    return new SetStmt(target, value);
                }
                case "ImplementsStmt":
                    return new ImplementsStmt(Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier")));
                case "OpenStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    var mode = HasToken(node, "APPEND") ? "Append"
                        : HasToken(node, "BINARY") ? "Binary"
                        : HasToken(node, "RANDOM") ? "Random"
                        : HasToken(node, "OUTPUT") ? "Output" : "Input";
                    return new OpenStmt(ParseExpr(values[0]), mode, ParseExpr(values[1]),
                        values.Count > 2 ? ParseExpr(values[2]) : null);
                }
                case "CloseStmt":
                    return new CloseStmt(RuleKids(node)
                        .Where(n => Rule(n).StartsWith("Vs")).Select(ParseExpr).ToList());
                case "PrintStmt":
                case "WriteStmt":
                {
                    var fileNo = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                    var outputList = RuleKids(node).FirstOrDefault(n => Rule(n) == "OutputList");
                    return new PrintFileStmt(fileNo, ParseOutputList(outputList),
                        Rule(node) == "WriteStmt");
                }
                case "InputStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return new InputFileStmt(ParseExpr(values[0]),
                        values.Skip(1).Select(ParseExpr).ToList());
                }
                case "LineInputStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return new LineInputStmt(ParseExpr(values[0]), ParseExpr(values[1]));
                }
                case "ResetStmt":
                    return new ResetStmt();
                case "EraseStmt":
                    return new EraseStmt(RuleKids(node)
                        .Where(n => Rule(n).StartsWith("Vs")).Select(ParseExpr).ToList());
                case "WithStmt":
                {
                    var isNew = HasToken(node, "New");
                    var targetNode = RuleKids(node).First(n => Rule(n) == "ImplicitCallStmt_InStmt");
                    var target = ParseExpr(targetNode);
                    if (isNew)
                    {
                        var typeName = target is NameExpr tn ? tn.Name
                            : throw new CompileException("With New needs a type name");
                        return new WithStmt(null, typeName, ParseInnerBlock(node));
                    }
                    return new WithStmt(target, null, ParseInnerBlock(node));
                }
                case "RaiseEventStmt":
                {
                    var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
                    return new RaiseEventStmt(name, ParseArgs(node));
                }
                case "RandomizeStmt":
                {
                    var seed = RuleKids(node).FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                    return new RandomizeStmt(seed is null ? null : ParseExpr(seed));
                }
                case "UnloadStmt":
                    return new UnloadStmt(ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs"))));

                case "GoSubStmt":
                    return new GoSubStmt(LabelName(node));
                case "ReturnStmt":
                    return new ReturnStmt();
                case "OnGoToStmt":
                case "OnGoSubStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return new OnGoToStmt(ParseExpr(values[0]),
                        values.Skip(1).Select(v => Ident(Descendants(v)
                            .First(n => Rule(n) == "AmbiguousIdentifier"))).ToList(),
                        Rule(node) == "OnGoSubStmt");
                }
                case "LsetStmt":
                case "RsetStmt":
                {
                    var target = ParseExpr(RuleKids(node)
                        .First(n => Rule(n) == "ImplicitCallStmt_InStmt"));
                    var value = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                    return new LSetStmt(target, value, Rule(node) == "RsetStmt");
                }
                case "PutStmt":
                case "GetStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return values.Count == 3
                        ? new PutGetStmt(Rule(node) == "PutStmt", ParseExpr(values[0]),
                            ParseExpr(values[1]), ParseExpr(values[2]))
                        : new PutGetStmt(Rule(node) == "PutStmt", ParseExpr(values[0]),
                            null, ParseExpr(values[1]));
                }
                case "SeekStmt":
                {
                    var values = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    return new SeekStmt(ParseExpr(values[0]), ParseExpr(values[1]));
                }
                case "KillStmt": return FileCmd("Kill", node);
                case "MkdirStmt": return FileCmd("MkDir", node);
                case "RmdirStmt": return FileCmd("RmDir", node);
                case "ChDirStmt": return FileCmd("ChDir", node);
                case "ChDriveStmt": return FileCmd("ChDrive", node);
                case "FilecopyStmt": return FileCmd("FileCopy", node);
                case "NameStmt": return FileCmd("Name", node);
                case "SetattrStmt": return FileCmd("SetAttr", node);
                case "WidthStmt": return FileCmd("Width", node);
                case "LockStmt": return FileCmd("Lock", node);
                case "UnlockStmt": return FileCmd("Unlock", node);
                case "BeepStmt": return FileCmd("Beep", node);
                case "SaveSettingStmt": return FileCmd("SaveSetting", node);
                case "DeleteSettingStmt": return FileCmd("DeleteSetting", node);
                case "AppActivateStmt": return FileCmd("AppActivate", node);
                case "SendkeysStmt": return FileCmd("SendKeys", node);
                case "DateStmt": return FileCmd("Date", node);
                case "TimeStmt": return FileCmd("Time", node);
                case "StopStmt": return FileCmd("Stop", node);
                case "LoadStmt": return FileCmd("Load", node);
                case "DeftypeStmt":
                    return new DimStmt(new List<FieldDecl>()); // pre-scanned
                default:
                    throw new CompileException(
                        $"Unsupported statement '{Rule(node)}' in phase 1: {node.GetText()[..Math.Min(60, node.GetText().Length)]}");
            }
        }

        private static string LabelName(ParserRuleContext node) =>
            Ident(Descendants(RuleKids(node).First(n => Rule(n).StartsWith("Vs")))
                .First(n => Rule(n) == "AmbiguousIdentifier"));

        private FileCommandStmt FileCmd(string kind, ParserRuleContext node) =>
            new(kind, RuleKids(node).Where(n => Rule(n).StartsWith("Vs"))
                .Select(ParseExpr).ToList());

        private List<(Expr? Value, char Sep)> ParseOutputList(ParserRuleContext? outputList)
        {
            var items = new List<(Expr?, char)>();
            if (outputList is null) return items;
            // Walk tokens/rules in order: expression, separator, ...
            Expr? pending = null;
            var havePending = false;
            foreach (var kid in Kids(outputList))
            {
                if (kid is ITerminalNode term)
                {
                    var t = term.GetText();
                    if (t is ";" or ",")
                    {
                        items.Add((havePending ? pending : null, t[0]));
                        pending = null;
                        havePending = false;
                    }
                    continue;
                }
                if (kid is ParserRuleContext rule && Rule(rule) == "OutputList_Expression")
                {
                    var valueNode = RuleKids(rule).FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                    if (valueNode is not null)
                    {
                        pending = ParseExpr(valueNode);
                    }
                    else if (HasToken(rule, "TAB") || HasToken(rule, "SPC"))
                    {
                        var arg = ParseArgs(rule).FirstOrDefault()?.Value
                            ?? new LiteralExpr(1L, VbType.Long, "1");
                        var fn = HasToken(rule, "TAB") ? "Tab" : "Spc";
                        pending = new CallExpr(new NameExpr(fn),
                            new List<CallArg> { new(arg, false) });
                    }
                    havePending = true;
                }
            }
            if (havePending) items.Add((pending, ' '));
            return items;
        }

        private Stmt ParseImplicitCall(ParserRuleContext node)
        {
            var inner = RuleKids(node).First();
            if (Rule(inner) == "ICS_B_MemberProcedureCall")
            {
                var text = inner.GetText();
                if (text.StartsWith("Debug.Print", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Debug .Print", StringComparison.OrdinalIgnoreCase))
                {
                    var args = ParseArgs(inner);
                    return new DebugPrintStmt(args.Select(a => a.Value!).ToList());
                }
                // obj.Method args / .Method args (With block) /
                // DotNet.Call ... statement form.
                var targetNode = RuleKids(inner).FirstOrDefault(
                    n => Rule(n) == "ImplicitCallStmt_InStmt");
                var memberName = Ident(RuleKids(inner).First(n => Rule(n) == "AmbiguousIdentifier"));
                Expr target = targetNode is null
                    ? new MemberExpr(null, memberName)
                    : new MemberExpr(ParseExpr(targetNode), memberName);
                return new CallStmt(new CallExpr(target, ParseArgs(inner)));
            }
            var name = Ident(RuleKids(inner).First(n => Rule(n) == "CertainIdentifier"));
            var callArgs = ParseArgs(inner);
            // "Error 53" statement (the grammar's errorStmt alternative
            // loses to the implicit-call alternative in prediction).
            if (string.Equals(name, "Error", StringComparison.OrdinalIgnoreCase) &&
                callArgs.Count == 1 && callArgs[0].Value is not null)
                return new ErrorStmt(callArgs[0].Value!);
            return new CallStmt(new CallExpr(new NameExpr(name), callArgs));
        }

        private Stmt ParseIf(ParserRuleContext node)
        {
            var branches = new List<(Expr, List<Stmt>)>();
            List<Stmt>? elseBody = null;
            if (Rule(node) == "InlineIfThenElse" || RuleKids(node).Any(n => Rule(n) == "BlockStmt"))
            {
                var cond = ParseExpr(RuleKids(node).First(n => Rule(n) == "IfConditionStmt")
                    .Pipe(c => RuleKids(c).First(n => Rule(n).StartsWith("Vs"))));
                var stmts = RuleKids(node).Where(n => Rule(n) == "BlockStmt").ToList();
                branches.Add((cond, new List<Stmt> { ParseStmt(RuleKids(stmts[0]).First()) }));
                if (stmts.Count > 1)
                    elseBody = new List<Stmt> { ParseStmt(RuleKids(stmts[1]).First()) };
                return new IfStmt(branches, elseBody);
            }
            foreach (var part in RuleKids(node))
            {
                switch (Rule(part))
                {
                    case "IfBlockStmt":
                    case "IfElseIfBlockStmt":
                    {
                        var condNode = RuleKids(part).First(n => Rule(n) == "IfConditionStmt");
                        var cond = ParseExpr(RuleKids(condNode).First(n => Rule(n).StartsWith("Vs")));
                        branches.Add((cond, ParseInnerBlock(part)));
                        break;
                    }
                    case "IfElseBlockStmt":
                        elseBody = ParseInnerBlock(part);
                        break;
                }
            }
            return new IfStmt(branches, elseBody);
        }

        private Stmt ParseSelect(ParserRuleContext node)
        {
            var value = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
            var cases = new List<CaseClause>();
            foreach (var sc in RuleKids(node).Where(n => Rule(n) == "SC_Case"))
            {
                var condNode = RuleKids(sc).First(n => Rule(n).StartsWith("CaseCond"));
                List<CaseCond>? conds = null;
                if (Rule(condNode) != "CaseCondElse")
                {
                    conds = new List<CaseCond>();
                    foreach (var ce in RuleKids(condNode))
                    {
                        var exprs = RuleKids(ce).Where(n => Rule(n).StartsWith("Vs")).ToList();
                        conds.Add(Rule(ce) switch
                        {
                            "CaseCondExprValue" => new CaseValue(ParseExpr(exprs[0])),
                            "CaseCondExprTo" => new CaseRange(ParseExpr(exprs[0]), ParseExpr(exprs[1])),
                            "CaseCondExprIs" => new CaseIs(
                                RuleKids(ce).First(n => Rule(n) == "ComparisonOperator").GetText(),
                                ParseExpr(exprs[0])),
                            _ => throw new CompileException($"Unsupported Case condition {Rule(ce)}"),
                        });
                    }
                }
                cases.Add(new CaseClause(conds, ParseInnerBlock(sc)));
            }
            return new SelectStmt(value, cases);
        }

        private List<CallArg> ParseArgs(ParserRuleContext node)
        {
            var argsCall = Descendants(node).FirstOrDefault(n => Rule(n) == "ArgsCall");
            if (argsCall is null) return new List<CallArg>();
            return ParseArgsCall(argsCall);
        }

        private List<CallArg> ParseArgsCall(ParserRuleContext argsCall)
        {
            // Walk direct children so omitted arguments (,,) keep
            // their slot: Err.Raise 513, , "msg" is 3 arguments.
            var args = new List<CallArg>();
            CallArg? current = null;
            var sawAny = false;
            foreach (var kid in Kids(argsCall))
            {
                if (kid is ParserRuleContext rule && Rule(rule) == "ArgCall")
                {
                    var expr = RuleKids(rule).FirstOrDefault(n => Rule(n).StartsWith("Vs"));
                    if (expr is not null && Rule(expr) == "VsAssign")
                    {
                        // Named argument: name:=value.
                        var parts = RuleKids(expr).ToList();
                        var argName = Ident(Descendants(parts[0])
                            .First(n => Rule(n) == "AmbiguousIdentifier"));
                        var valueNode = parts.First(n => Rule(n).StartsWith("Vs"));
                        current = new CallArg(ParseExpr(valueNode),
                            HasToken(rule, "ByVal"), argName);
                    }
                    else
                    {
                        // A parenthesized variable argument forces
                        // ByVal in VB6: Inc (x) does not modify x.
                        var parenByVal = expr is not null &&
                            Rule(expr) == "VsStruct";
                        current = new CallArg(
                            expr is null ? null : ParseExpr(expr),
                            HasToken(rule, "ByVal") || parenByVal);
                    }
                    sawAny = true;
                }
                else if (kid.GetText() == ",")
                {
                    args.Add(current ?? new CallArg(null, false));
                    current = null;
                    sawAny = true;
                }
            }
            if (sawAny) args.Add(current ?? new CallArg(null, false));
            return args;
        }

        // ---- expressions -------------------------------------------------
        private Expr ParseExpr(ParserRuleContext node)
        {
            switch (Rule(node))
            {
                case "VsLiteral":
                    return ParseLiteral(RuleKids(node).First());
                case "VsStruct":
                {
                    var inner = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    if (inner.Count != 1)
                        throw new CompileException("Parenthesized list is not supported in phase 1");
                    return ParseExpr(inner[0]);
                }
                case "VsNegation":
                    return new UnaryExpr("-", ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs"))));
                case "VsPlus":
                    return ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                case "VsNot":
                    return new UnaryExpr("Not", ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs"))));
                case "VsICS":
                    return ParseExpr(RuleKids(node).First());
                case "VsNew":
                {
                    // Hybrid H1: New <type>(constructor args).
                    var typeNode = RuleKids(node).First(n => Rule(n) == "Type");
                    var vbType = ParseTypeNode(typeNode);
                    var args = ParseArgs(node);
                    return new NewExpr(vbType.Name ?? typeNode.GetText(),
                        args.Count > 0 ? args : null, vbType);
                }
                case "VsNewLegacy":
                {
                    var inner = ParseExpr(RuleKids(node).First(n => Rule(n).StartsWith("Vs")));
                    string? DottedName(Expr e) => e switch
                    {
                        NameExpr nn => nn.Name,
                        MemberExpr mm when mm.Target is not null &&
                            DottedName(mm.Target) is { } prefix =>
                            prefix + "." + mm.Name,
                        _ => null,
                    };
                    return DottedName(inner) is { } typeName
                        ? new NewExpr(typeName)
                        : throw new CompileException($"Unsupported New expression: {node.GetText()}");
                }
                case "VsTypeOf":
                {
                    var tof = RuleKids(node).First();
                    var target = ParseExpr(RuleKids(tof).First(n => Rule(n).StartsWith("Vs")));
                    var typeNode = RuleKids(tof).FirstOrDefault(n => Rule(n) == "Type");
                    if (typeNode is not null)
                        return new BinaryExpr("TypeOfIs", target,
                            new TypeExpr(ParseTypeNode(typeNode)));
                    // The grammar's optional IS type is ambiguous with
                    // the outer Is comparison; when it is not consumed
                    // here, the VsIs case below combines the two. Or
                    // the inner valueStmt consumed "c Is Counter" as
                    // an Is comparison; reinterpret it.
                    if (target is BinaryExpr { Op: "Is" } isExpr &&
                        isExpr.Right is NameExpr)
                        return new BinaryExpr("TypeOfIs", isExpr.Left, isExpr.Right);
                    return new BinaryExpr("TypeOfIs", target, new NameExpr(""));
                }
                case "VsMid":
                {
                    var mid = RuleKids(node).First();
                    return new CallExpr(new NameExpr("Mid"), ParseArgs(mid));
                }
                case "ImplicitCallStmt_InStmt":
                    return ParseExpr(RuleKids(node).First());
                case "ICS_S_VariableOrProcedureCall":
                {
                    var name = Ident(RuleKids(node).First(n => Rule(n) == "AmbiguousIdentifier"));
                    return new NameExpr(name);
                }
                case "ICS_S_ProcedureOrArrayCall":
                {
                    var idNode = RuleKids(node).FirstOrDefault(n =>
                        Rule(n) is "AmbiguousIdentifier" or "BaseType");
                    var name = idNode is null
                        ? throw new CompileException($"Unsupported call form: {node.GetText()}")
                        : Ident(idNode);
                    // Chained indexer grid(0)(1): one ArgsCall per
                    // parenthesized group, nested calls.
                    Expr result = new NameExpr(name);
                    var groups = RuleKids(node)
                        .Where(n => Rule(n) == "ArgsCall").ToList();
                    if (groups.Count == 0)
                        return new CallExpr(result, new List<CallArg>());
                    foreach (var group in groups)
                        result = new CallExpr(result, ParseArgsCall(group));
                    return result;
                }
                case "ICS_S_MembersCall":
                {
                    Expr? target = null;
                    foreach (var part in RuleKids(node))
                    {
                        if (Rule(part) == "ICS_S_MemberCall")
                        {
                            var inner = RuleKids(part).First();
                            var member = ParseExpr(inner);
                            target = member switch
                            {
                                NameExpr n => new MemberExpr(target, n.Name),
                                CallExpr c when c.Target is NameExpr cn =>
                                    new CallExpr(new MemberExpr(target, cn.Name), c.Args),
                                _ => throw new CompileException($"Unsupported member: {part.GetText()}"),
                            };
                        }
                        else
                        {
                            target = ParseExpr(part);
                        }
                    }
                    return target ?? throw new CompileException($"Bad member call: {node.GetText()}");
                }
                default:
                {
                    // Binary operators: VsPow, VsDiv, ... VsImp
                    var op = Rule(node) switch
                    {
                        "VsPow" => "^", "VsDiv" => HasToken(node, "\\") ? "\\" : "/", "VsMult" => "*",
                        "VsMod" => "Mod", "VsAdd" => "+", "VsMinus" => "-",
                        "VsAmp" => "&", "VsEq" => "=", "VsNeq" => "<>",
                        "VsLt" => "<", "VsGt" => ">", "VsLeq" => "<=",
                        "VsGeq" => ">=", "VsAnd" => "And", "VsOr" => "Or",
                        "VsXor" => "Xor", "VsEqv" => "Eqv", "VsImp" => "Imp",
                        "VsLike" => "Like", "VsIs" => "Is",
                        _ => throw new CompileException(
                            $"Unsupported expression '{Rule(node)}' in phase 1: {node.GetText()[..Math.Min(60, node.GetText().Length)]}"),
                    };
                    var operands = RuleKids(node).Where(n => Rule(n).StartsWith("Vs")).ToList();
                    if (operands.Count != 2)
                        throw new CompileException($"Bad binary expression: {node.GetText()}");
                    var left = ParseExpr(operands[0]);
                    var right = ParseExpr(operands[1]);
                    if (op == "Is" && left is BinaryExpr { Op: "TypeOfIs" } tof &&
                        tof.Right is NameExpr { Name: "" } && right is NameExpr typeName)
                        return new BinaryExpr("TypeOfIs", tof.Left, typeName);
                    if (op == "Is" && left is BinaryExpr { Op: "TypeOfIs" } tof2 &&
                        tof2.Right is NameExpr { Name: "" })
                        throw new CompileException(
                            "TypeOf ... Is with a generic .NET type needs the type " +
                            "written directly after Is, e.g. TypeOf v Is List(Of String)");
                    return new BinaryExpr(op, left, right);
                }
            }
        }

        private Expr ParseLiteral(ParserRuleContext node)
        {
            var text = node.GetText();
            switch (Rule(node))
            {
                case "Literal":
                    return ParseLiteralToken(text);
                default:
                    return ParseLiteralToken(text);
            }
        }

        private static Expr ParseLiteralToken(string text)
        {
            if (text.StartsWith('"'))
                return new LiteralExpr(text[1..^1].Replace("\"\"", "\""), VbType.String, text);
            if (text.Equals("True", StringComparison.OrdinalIgnoreCase))
                return new LiteralExpr(true, VbType.Boolean, text);
            if (text.Equals("False", StringComparison.OrdinalIgnoreCase))
                return new LiteralExpr(false, VbType.Boolean, text);
            if (text.Equals("Nothing", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Null", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("Empty", StringComparison.OrdinalIgnoreCase))
                return new LiteralExpr(null, VbType.Variant, text);
            if (text.StartsWith('#') && text.Length > 1 && !text.EndsWith('#'))
            {
                // File number: #1 literal or #f variable (FreeFile idiom).
                var rest = text[1..];
                if (int.TryParse(rest, out var fileNo))
                    return new LiteralExpr((long)fileNo, VbType.Long, text);
                return new NameExpr(rest);
            }
            if (text.StartsWith('#') && text.EndsWith('#') && text.Length > 2)
            {
                var inner = text[1..^1];
                var dt = DateTime.Parse(inner, CultureInfo.InvariantCulture);
                // Time-only literal (#3:30 PM#) is 1899-12-30 in VB6,
                // not today (DateTime.Parse fills in the current date).
                if (!inner.Any(c => c is '/' or '-') &&
                    !inner.Any(char.IsLetter))
                    dt = new DateTime(1899, 12, 30, dt.Hour, dt.Minute, dt.Second);
                else if (inner.Contains(':') && !inner.Any(c => c is '/' or '-') &&
                         !System.Text.RegularExpressions.Regex.IsMatch(inner,
                             @"[A-Za-z]{3,}"))
                    dt = new DateTime(1899, 12, 30, dt.Hour, dt.Minute, dt.Second);
                return new LiteralExpr(dt, VbType.Date, text);
            }
            if (text.StartsWith("&H", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("&O", StringComparison.OrdinalIgnoreCase))
            {
                var radix = char.ToUpperInvariant(text[1]) == 'H' ? 16 : 8;
                var digits = text[2..].TrimEnd('&');
                var forceLong = text.EndsWith('&');
                var raw = Convert.ToInt64(digits, radix);
                // VB6: &HFFFF is Integer -1, &H10000 is Long,
                // &HFFFFFFFF is Long -1; a trailing & forces Long.
                if (!forceLong && raw <= 0xFFFF)
                    return new LiteralExpr((long)(short)raw, VbType.Integer, text);
                if (raw <= 0xFFFFFFFFL)
                    return new LiteralExpr((long)(int)raw, VbType.Long, text);
                throw new CompileException($"Literal out of range: {text}");
            }
            var suffix = text.Length > 0 && text[^1] is '%' or '&' or '!' or '#' or '@'
                ? text[^1] : '\0';
            var cleaned = text.TrimEnd('%', '&', '!', '#', '@')
                .Replace('D', 'E').Replace('d', 'E');
            var isFloat = cleaned.Contains('.') ||
                          cleaned.Contains('E');
            if (isFloat || suffix is '!' or '#' or '@')
            {
                var d = double.Parse(cleaned, CultureInfo.InvariantCulture);
                return suffix switch
                {
                    '!' => new LiteralExpr((float)d, VbType.Single, text),
                    '@' => new LiteralExpr((decimal)d,
                        new VbType(VbTypeKind.Currency), text),
                    _ => new LiteralExpr(d, VbType.Double, text),
                };
            }
            if (long.TryParse(cleaned, out var l))
            {
                return suffix switch
                {
                    '%' => l is >= short.MinValue and <= short.MaxValue
                        ? new LiteralExpr(l, VbType.Integer, text)
                        : throw new CompileException($"Literal out of range: {text}"),
                    '&' => new LiteralExpr(l, VbType.Long, text),
                    _ => l is >= short.MinValue and <= short.MaxValue
                        ? new LiteralExpr(l, VbType.Integer, text)
                        : l is >= int.MinValue and <= int.MaxValue
                            ? new LiteralExpr(l, VbType.Long, text)
                            // Beyond Long: VB6 makes it Double, but keep
                            // the exact digits so a hybrid LongLong
                            // initializer does not lose precision.
                            : new LiteralExpr(l, VbType.Double, text),
                };
            }
            throw new CompileException($"Unsupported literal: {text}");
        }
    }
}

internal static class PipeExt
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
