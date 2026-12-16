namespace MuseVB.Compiler;

// AST for the VB6 subset of roadmap phases 1-2 (language core +
// error handling, file I/O, classes, .NET direct calls).
// The parser (Parser.cs) builds this from the ANTLR parse tree;
// semantic analysis + code generation (CodeGen.cs) consume it.
// Anything outside the subset is a compile error, never a silent
// mis-generation.

public enum VbTypeKind
{
    Variant, Boolean, Byte, Integer, Long, Single, Double,
    String, Date, Currency, Object, UserType, EnumType, Void,
    // Hybrid H1 (MuseVB-HYBRID-DESIGN.md §3): LongLong = 64-bit (the
    // existing Long keeps its VB6 32-bit meaning), Decimal = .NET
    // name for the decimal type, DotNet = a resolved .NET type
    // (Name is the full name after CodeGen normalization; TypeArgs
    // holds generic arguments, each already type-unified).
    LongLong, Decimal, DotNet,
}

public sealed record VbType(VbTypeKind Kind, string? Name = null, bool IsArray = false,
    List<VbType>? TypeArgs = null, int FixedLength = 0)
{
    public static readonly VbType Variant = new(VbTypeKind.Variant);
    public static readonly VbType Boolean = new(VbTypeKind.Boolean);
    public static readonly VbType Byte = new(VbTypeKind.Byte);
    public static readonly VbType Integer = new(VbTypeKind.Integer);
    public static readonly VbType Long = new(VbTypeKind.Long);
    public static readonly VbType Single = new(VbTypeKind.Single);
    public static readonly VbType Double = new(VbTypeKind.Double);
    public static readonly VbType String = new(VbTypeKind.String);
    public static readonly VbType Date = new(VbTypeKind.Date);
    public static readonly VbType Void = new(VbTypeKind.Void);
    public static readonly VbType Object = new(VbTypeKind.Object);

    public bool IsNumeric => Kind is VbTypeKind.Byte or VbTypeKind.Integer
        or VbTypeKind.Long or VbTypeKind.LongLong or VbTypeKind.Single
        or VbTypeKind.Double or VbTypeKind.Currency or VbTypeKind.Decimal;
}

public enum ModuleKind { Standard, Class, Form }

public sealed record ModuleAst(
    string Name,
    List<FieldDecl> Fields,
    List<ConstDecl> Consts,
    List<EnumDecl> Enums,
    List<TypeDecl> Types,
    List<ProcDecl> Procs,
    ModuleKind Kind = ModuleKind.Standard,
    List<string>? Implements = null,
    List<EventDecl>? Events = null,
    bool OptionCompareText = false,
    int OptionBase = 0,
    List<(string Name, string ControlType)>? Controls = null,
    // Phase 3: .frm designer tree (FrmModel.cs), shared with the form
    // designer. Null for .bas/.cls and form code without a designer
    // section. Controls above is the flattened, de-duplicated view
    // (control arrays appear once) used for name resolution.
    FrmDocument? Designer = null,
    // Hybrid H1: file-level Imports namespaces (opt-in per file).
    List<string>? Imports = null);

public sealed record EventDecl(string Name, List<ParamDecl> Params);

public sealed record FieldDecl(
    string Name, VbType Type, List<(Expr? Lower, Expr Upper)>? Bounds,
    bool IsPublic, bool WithEvents = false, bool AsNew = false,
    // Hybrid H1: Dim x As T = <expr> initializer (additive syntax).
    Expr? Initializer = null, bool IsStatic = false);
public sealed record ConstDecl(string Name, VbType? Type, Expr Value, bool IsPublic);
public sealed record EnumDecl(string Name, List<(string Name, Expr? Value)> Members);
public sealed record TypeDecl(string Name, List<(string Name, VbType Type, List<(Expr? Lower, Expr Upper)>? Bounds)> Fields);

public sealed record ParamDecl(
    string Name, VbType Type, bool ByRef, bool Optional,
    Expr? Default, bool ParamArray, bool IsArray);

public enum ProcKind { Sub, Function, PropertyGet, PropertyLet, PropertySet }

public sealed record ProcDecl(
    string Name, bool IsFunction, VbType ReturnType,
    List<ParamDecl> Params, List<Stmt> Body, bool IsPublic,
    ProcKind Kind = ProcKind.Sub, bool IsStaticProc = false,
    // Attribute VB_UserMemId = 0: the class default member.
    bool IsDefault = false,
    // Declare Function/Sub ... Lib "..." [Alias "..."]: Body is empty,
    // CodeGen emits a P/Invoke wrapper instead of a body.
    string? DeclareLib = null, string? DeclareAlias = null);

// ---- statements -------------------------------------------------------
public abstract record Stmt;
public sealed record DimStmt(List<FieldDecl> Decls) : Stmt;
public sealed record AssignStmt(Expr Target, Expr Value) : Stmt;
public sealed record CallStmt(Expr Call) : Stmt;
public sealed record IfStmt(List<(Expr Cond, List<Stmt> Body)> Branches, List<Stmt>? Else) : Stmt;
public sealed record SelectStmt(Expr Value, List<CaseClause> Cases) : Stmt;
public sealed record CaseClause(List<CaseCond>? Conds, List<Stmt> Body); // null Conds = Case Else
public abstract record CaseCond;
public sealed record CaseValue(Expr Value) : CaseCond;
public sealed record CaseRange(Expr From, Expr To) : CaseCond;
public sealed record CaseIs(string Op, Expr Value) : CaseCond;
public sealed record ForStmt(string Var, Expr From, Expr To, Expr? Step, List<Stmt> Body) : Stmt;
public sealed record ForEachStmt(string Var, Expr Collection, List<Stmt> Body) : Stmt;
public sealed record DoStmt(Expr? PreCond, bool PreUntil, Expr? PostCond, bool PostUntil, List<Stmt> Body) : Stmt;
public sealed record WhileStmt(Expr Cond, List<Stmt> Body) : Stmt;
public sealed record ExitStmt(string What) : Stmt; // For/Do/Sub/Function
public sealed record ReDimStmt(string Name, List<(Expr? Lower, Expr Upper)> Bounds, bool Preserve) : Stmt;
public sealed record ConstStmt(List<ConstDecl> Decls) : Stmt;
public sealed record DebugPrintStmt(List<Expr> Args) : Stmt;
public sealed record EndStmt : Stmt;
// Phase 2 statements.
public sealed record LabelStmt(string Name) : Stmt;
public sealed record GoToStmt(string Label) : Stmt;
public enum OnErrorMode { GoToLabel, ResumeNext, GoToZero, GoToMinusOne }
public sealed record OnErrorStmt(OnErrorMode Mode, string? Label) : Stmt;
public enum ResumeMode { Retry, Next, Label }
public sealed record ResumeStmt(ResumeMode Mode, string? Label) : Stmt;
public sealed record ErrorStmt(Expr Number) : Stmt;
public sealed record SetStmt(Expr Target, Expr Value) : Stmt;
public sealed record OpenStmt(Expr Path, string Mode, Expr FileNumber, Expr? RecordLength = null) : Stmt;
public sealed record CloseStmt(List<Expr> FileNumbers) : Stmt; // empty = all
public sealed record PrintFileStmt(Expr FileNumber, List<(Expr? Value, char Sep)> Items, bool IsWrite) : Stmt;
public sealed record InputFileStmt(Expr FileNumber, List<Expr> Targets) : Stmt;
public sealed record LineInputStmt(Expr FileNumber, Expr Target) : Stmt;
public sealed record ResetStmt : Stmt;
public sealed record EraseStmt(List<Expr> Targets) : Stmt;
public sealed record WithStmt(Expr? Target, string? NewType, List<Stmt> Body) : Stmt;
public sealed record RaiseEventStmt(string Name, List<CallArg> Args) : Stmt;
public sealed record RandomizeStmt(Expr? Seed) : Stmt;
public sealed record UnloadStmt(Expr Target) : Stmt;
public sealed record ImplementsStmt(string Name) : Stmt;
// 2026-12-14 ERP-idiom audit additions.
public sealed record GoSubStmt(string Label) : Stmt;
public sealed record ReturnStmt : Stmt;
public sealed record OnGoToStmt(Expr Index, List<string> Labels, bool IsGoSub) : Stmt;
public sealed record LSetStmt(Expr Target, Expr Value, bool Right) : Stmt;
public sealed record PutGetStmt(bool IsPut, Expr FileNumber, Expr? Record, Expr TargetOrValue) : Stmt;
public sealed record SeekStmt(Expr FileNumber, Expr Position) : Stmt;
// Kill/MkDir/RmDir/ChDir/ChDrive/FileCopy/Name/SetAttr/Width/Lock/
// Unlock/Beep/SaveSetting/DeleteSetting/AppActivate/SendKeys/Date/Time/
// Stop/Load: one runtime dispatch (VB.FileCommand).
public sealed record FileCommandStmt(string Kind, List<Expr> Args) : Stmt;

// ---- expressions ------------------------------------------------------
public abstract record Expr;
public sealed record LiteralExpr(object? Value, VbType Type, string Raw) : Expr;
public sealed record NameExpr(string Name) : Expr;
public sealed record MemberExpr(Expr? Target, string Name) : Expr; // null target = With-block .Name
// Hybrid H1: New <type>(args) — Type carries the written type
// (generic args included) when the grammar parsed a type; TypeName
// is the plain/dotted name for legacy New expressions.
public sealed record NewExpr(string TypeName, List<CallArg>? Args = null,
    VbType? Type = null) : Expr;
// Hybrid H1: a type used as an expression operand (TypeOf x Is T).
public sealed record TypeExpr(VbType Type) : Expr;
public sealed record CallExpr(Expr Target, List<CallArg> Args) : Expr;
public sealed record CallArg(Expr? Value, bool ForceByVal, string? Name = null);
public sealed record BinaryExpr(string Op, Expr Left, Expr Right) : Expr;
public sealed record UnaryExpr(string Op, Expr Operand) : Expr;

public sealed class CompileException(string message) : Exception(message)
{
    /// <summary>Generated C# when the failure is a generated-code
    /// compile error: musevbc writes it to obj/ for inspection
    /// instead of dumping thousands of lines into the error
    /// message (2026-12-14 user paste).</summary>
    public string? GeneratedCSharp { get; init; }
}
