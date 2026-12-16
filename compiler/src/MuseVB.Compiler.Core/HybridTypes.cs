namespace MuseVB.Compiler;

/// <summary>
/// Hybrid H1 (MuseVB-HYBRID-DESIGN.md §3-§4): .NET types in VB6
/// declarations. At CodeGen construction every written type is
/// normalized once, per module:
///  - project types (class/form/UDT/Enum/standard module), ADODB
///    shims and OCX wrappers keep their existing meaning — existing
///    symbols always shadow .NET types (§4 name resolution order);
///  - otherwise the name is resolved as a .NET type, first as a
///    full name, then under each file-level Imports namespace;
///  - generic arguments are type-unified recursively, so
///    List(Of Long) is List&lt;int&gt; (Long keeps VB6 meaning).
/// A resolved type becomes VbTypeKind.DotNet with the full name, so
/// later code generation needs no module context. Unresolved plain
/// names stay UserType and fail in ValidateTypes exactly as before;
/// unresolved generic names are a clear compile error here.
/// </summary>
public sealed partial class CodeGen
{
    private void NormalizeHybridTypes()
    {
        for (var i = 0; i < _modules.Count; i++)
        {
            var m = _modules[i];
            var normalized = m with
            {
                Fields = m.Fields.Select(f => NormalizeField(f, m)).ToList(),
                Consts = m.Consts.Select(c => c with
                {
                    Type = c.Type is null ? null : ResolveWrittenType(c.Type, m),
                    Value = RewriteExpr(c.Value, m),
                }).ToList(),
                Types = m.Types.Select(t => t with
                {
                    Fields = t.Fields.Select(f =>
                        (f.Name, ResolveWrittenType(f.Type, m), f.Bounds)).ToList(),
                }).ToList(),
                Events = (m.Events ?? new List<EventDecl>()).Select(e => e with
                {
                    Params = e.Params.Select(p => NormalizeParam(p, m)).ToList(),
                }).ToList(),
                Procs = m.Procs.Select(p => p with
                {
                    ReturnType = ResolveWrittenType(p.ReturnType, m),
                    Params = p.Params.Select(par => NormalizeParam(par, m)).ToList(),
                    Body = p.Body.Select(st => RewriteStmt(st, m)).ToList(),
                }).ToList(),
            };
            _modules[i] = normalized;
            switch (normalized.Kind)
            {
                case ModuleKind.Class: _classes[normalized.Name] = normalized; break;
                case ModuleKind.Form: _forms[normalized.Name] = normalized; break;
                default: _standard[normalized.Name] = normalized; break;
            }
        }
    }

    private FieldDecl NormalizeField(FieldDecl f, ModuleAst module) => f with
    {
        Type = ResolveWrittenType(f.Type, module),
        Initializer = f.Initializer is null ? null : RewriteExpr(f.Initializer, module),
    };

    private ParamDecl NormalizeParam(ParamDecl p, ModuleAst module) => p with
    {
        Type = ResolveWrittenType(p.Type, module),
        Default = p.Default is null ? null : RewriteExpr(p.Default, module),
    };

    private bool IsProjectTypeName(string name) =>
        string.Equals(name, "Collection", StringComparison.OrdinalIgnoreCase)
        || IsClassType(name) || IsFormType(name) || _standard.ContainsKey(name)
        || IsAdoType(name) || OcxWrapperTypeFor(name) is not null
        || _modules.Any(m => m.Types.Any(t =>
            string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
        || _modules.Any(m => m.Enums.Any(e =>
            string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)));

    private VbType ResolveWrittenType(VbType t, ModuleAst module)
    {
        var args = t.TypeArgs?.Select(a => ResolveWrittenType(a, module)).ToList();
        if (t.Kind != VbTypeKind.UserType || t.Name is null)
            return t with { TypeArgs = args };
        if (IsProjectTypeName(t.Name))
        {
            if (args is { Count: > 0 })
                throw new CompileException(
                    $"Generic type '{t.Name}(Of ...)' in module {module.Name}: " +
                    "user-defined generic types are not supported yet (hybrid H4)");
            return t;
        }
        var arity = args?.Count ?? 0;
        foreach (var candidate in TypeCandidates(t.Name, module))
        {
            var lookup = arity > 0 ? candidate + "`" + arity : candidate;
            var type = TryResolveDotNetType(lookup);
            if (type is null) continue;
            if (!IsAllowedDotNetType(type))
                throw new CompileException(
                    $"Type '{t.Name}' in module {module.Name} resolves to " +
                    $"'{type.FullName}', which is not in the System.* allow-list " +
                    "and not in a referenced assembly. Add a project reference " +
                    "(Project > Add Reference) to use it.");
            // Validate generic arguments actually construct.
            if (arity > 0)
            {
                var argTypes = args!.Select(SystemTypeOf).ToArray();
                if (argTypes.All(a => a is not null))
                {
                    try { _ = type.MakeGenericType(argTypes!); }
                    catch (Exception ex)
                    {
                        throw new CompileException(
                            $"Type '{t.Name}(Of ...)' in module {module.Name}: " +
                            $"generic arguments do not satisfy the type ({ex.Message})");
                    }
                }
            }
            var fullName = type.FullName!;
            var tick = fullName.IndexOf('`');
            if (tick >= 0) fullName = fullName[..tick];
            return new VbType(VbTypeKind.DotNet, fullName.Replace('+', '.'),
                t.IsArray, args);
        }
        if (arity > 0)
            throw new CompileException(
                $"Unknown generic type '{t.Name}(Of ...)' in module {module.Name}. " +
                "Check the spelling, add an Imports for its namespace, " +
                "or write the full name (e.g. System.Collections.Generic.List(Of String)).");
        return t; // ValidateTypes reports the unknown plain name.
    }

    private static IEnumerable<string> TypeCandidates(string name, ModuleAst module)
    {
        yield return name;
        foreach (var ns in module.Imports ?? new List<string>())
            yield return ns + "." + name;
    }

    /// <summary>System.Type for a normalized VbType, or null when it
    /// cannot exist before compilation (project class generic arg).</summary>
    private Type? SystemTypeOf(VbType t)
    {
        if (t.IsArray) return null;
        return t.Kind switch
        {
            VbTypeKind.Boolean => typeof(bool),
            VbTypeKind.Byte => typeof(byte),
            VbTypeKind.Integer => typeof(short),
            VbTypeKind.Long => typeof(int),
            VbTypeKind.LongLong => typeof(long),
            VbTypeKind.Single => typeof(float),
            VbTypeKind.Double => typeof(double),
            VbTypeKind.String => typeof(string),
            VbTypeKind.Date => typeof(DateTime),
            VbTypeKind.Currency or VbTypeKind.Decimal => typeof(decimal),
            VbTypeKind.Variant or VbTypeKind.Object => typeof(object),
            VbTypeKind.DotNet => DotNetSystemType(t),
            _ => null,
        };
    }

    /// <summary>Constructed System.Type for a normalized DotNet
    /// VbType, or null when a generic argument is a project type.</summary>
    private Type? DotNetSystemType(VbType t)
    {
        var arity = t.TypeArgs?.Count ?? 0;
        var definition = TryResolveDotNetType(
            arity > 0 ? t.Name + "`" + arity : t.Name!);
        if (definition is null) return null;
        if (arity == 0) return definition;
        var argTypes = t.TypeArgs!.Select(SystemTypeOf).ToArray();
        if (argTypes.Any(a => a is null)) return null;
        try { return definition.MakeGenericType(argTypes!); }
        catch { return null; }
    }

    /// <summary>Encoded RefType name ("dotnet:..." payload) that
    /// ResolveDotNetType can read back, generic args in brackets.</summary>
    private string EncodedDotNetName(VbType t)
    {
        var arity = t.TypeArgs?.Count ?? 0;
        if (arity == 0) return t.Name!;
        var args = t.TypeArgs!.Select(a => a.Kind == VbTypeKind.DotNet
            ? EncodedDotNetName(a)
            : SystemTypeOf(a)?.FullName ?? "System.Object");
        return $"{t.Name}`{arity}[{string.Join(",", args)}]";
    }

    private string CsDotNetType(VbType t)
    {
        var name = "global::" + t.Name;
        if (t.TypeArgs is { Count: > 0 })
            name += "<" + string.Join(", ", t.TypeArgs.Select(a => CsType(a))) + ">";
        return name;
    }

    private bool IsDotNetValueType(VbType t) =>
        t.Kind == VbTypeKind.DotNet && DotNetSystemType(t) is { IsValueType: true };

    /// <summary>Map a reflected .NET type back to a VbType for hybrid
    /// member access: primitives unify with VB6 kinds (Int64 is
    /// LongLong here; the legacy DotNet.Call mapping keeps Long),
    /// everything else stays a DotNet type.</summary>
    private VbType MapHybridType(Type t)
    {
        if (t == typeof(string)) return VbType.String;
        if (t == typeof(bool)) return VbType.Boolean;
        if (t == typeof(int)) return VbType.Long;
        if (t == typeof(long)) return new VbType(VbTypeKind.LongLong);
        if (t == typeof(short)) return VbType.Integer;
        if (t == typeof(byte)) return VbType.Byte;
        if (t == typeof(double)) return VbType.Double;
        if (t == typeof(float)) return VbType.Single;
        if (t == typeof(decimal)) return new VbType(VbTypeKind.Decimal);
        if (t == typeof(DateTime)) return VbType.Date;
        if (t == typeof(void)) return VbType.Void;
        if (t == typeof(object)) return VbType.Object;
        if (t.IsArray)
            return MapHybridType(t.GetElementType()!) with { IsArray = true };
        var fullName = t.FullName ?? t.Name;
        List<VbType>? args = null;
        if (t.IsGenericType)
        {
            var tick = fullName.IndexOf('`');
            if (tick >= 0) fullName = fullName[..tick];
            args = t.GetGenericArguments().Select(MapHybridType).ToList();
        }
        return new VbType(VbTypeKind.DotNet, fullName.Replace('+', '.'),
            false, args);
    }

    /// <summary>Resolve a dotted chain as a .NET type for static
    /// member access (File.ReadAllText, System.IO.Path.Combine).
    /// Existing symbols shadow: a variable/module/form/enum with the
    /// first segment's name means this is not a type reference.</summary>
    private Type? TryResolveStaticType(string dotted, Ctx ctx)
    {
        var first = dotted.Split('.')[0];
        if (Lookup(first, ctx) is not null
            || _standard.ContainsKey(first) || _forms.ContainsKey(first)
            || IsProjectTypeName(first)
            || string.Equals(first, "Err", StringComparison.OrdinalIgnoreCase)
            || string.Equals(first, "DotNet", StringComparison.OrdinalIgnoreCase)
            || string.Equals(first, "Me", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var candidate in TypeCandidates(dotted, ctx.Module))
        {
            var type = TryResolveDotNetType(candidate);
            if (type is not null && IsAllowedDotNetType(type)) return type;
        }
        return null;
    }

    private static string? DottedChain(Expr? e) => e switch
    {
        NameExpr n => n.Name,
        MemberExpr m when m.Target is not null &&
            DottedChain(m.Target) is { } prefix => prefix + "." + m.Name,
        _ => null,
    };

    // ---- AST rewriting (type normalization inside bodies) --------------
    private Stmt RewriteStmt(Stmt stmt, ModuleAst module) => stmt switch
    {
        DimStmt d => new DimStmt(d.Decls.Select(f => NormalizeField(f, module)).ToList()),
        ConstStmt c => new ConstStmt(c.Decls.Select(x => x with
        {
            Type = x.Type is null ? null : ResolveWrittenType(x.Type, module),
            Value = RewriteExpr(x.Value, module),
        }).ToList()),
        AssignStmt a => new AssignStmt(RewriteExpr(a.Target, module), RewriteExpr(a.Value, module)),
        SetStmt s => new SetStmt(RewriteExpr(s.Target, module), RewriteExpr(s.Value, module)),
        CallStmt c => new CallStmt(RewriteExpr(c.Call, module)),
        IfStmt i => new IfStmt(
            i.Branches.Select(b => (RewriteExpr(b.Cond, module),
                b.Body.Select(st => RewriteStmt(st, module)).ToList())).ToList(),
            i.Else?.Select(st => RewriteStmt(st, module)).ToList()),
        SelectStmt sel => new SelectStmt(RewriteExpr(sel.Value, module),
            sel.Cases.Select(c => new CaseClause(
                c.Conds?.Select(cond => RewriteCaseCond(cond, module)).ToList(),
                c.Body.Select(st => RewriteStmt(st, module)).ToList())).ToList()),
        ForStmt f => new ForStmt(f.Var, RewriteExpr(f.From, module),
            RewriteExpr(f.To, module),
            f.Step is null ? null : RewriteExpr(f.Step, module),
            f.Body.Select(st => RewriteStmt(st, module)).ToList()),
        ForEachStmt fe => new ForEachStmt(fe.Var, RewriteExpr(fe.Collection, module),
            fe.Body.Select(st => RewriteStmt(st, module)).ToList()),
        DoStmt d => new DoStmt(
            d.PreCond is null ? null : RewriteExpr(d.PreCond, module), d.PreUntil,
            d.PostCond is null ? null : RewriteExpr(d.PostCond, module), d.PostUntil,
            d.Body.Select(st => RewriteStmt(st, module)).ToList()),
        WhileStmt w => new WhileStmt(RewriteExpr(w.Cond, module),
            w.Body.Select(st => RewriteStmt(st, module)).ToList()),
        WithStmt w => new WithStmt(
            w.Target is null ? null : RewriteExpr(w.Target, module), w.NewType,
            w.Body.Select(st => RewriteStmt(st, module)).ToList()),
        DebugPrintStmt d => new DebugPrintStmt(
            d.Args.Select(a => RewriteExpr(a, module)).ToList()),
        ErrorStmt e => new ErrorStmt(RewriteExpr(e.Number, module)),
        OpenStmt o => new OpenStmt(RewriteExpr(o.Path, module), o.Mode,
            RewriteExpr(o.FileNumber, module),
            o.RecordLength is null ? null : RewriteExpr(o.RecordLength, module)),
        LSetStmt l => new LSetStmt(RewriteExpr(l.Target, module),
            RewriteExpr(l.Value, module), l.Right),
        PutGetStmt pg => new PutGetStmt(pg.IsPut,
            RewriteExpr(pg.FileNumber, module),
            pg.Record is null ? null : RewriteExpr(pg.Record, module),
            RewriteExpr(pg.TargetOrValue, module)),
        SeekStmt sk => new SeekStmt(RewriteExpr(sk.FileNumber, module),
            RewriteExpr(sk.Position, module)),
        OnGoToStmt og => new OnGoToStmt(RewriteExpr(og.Index, module),
            og.Labels, og.IsGoSub),
        FileCommandStmt fc => new FileCommandStmt(fc.Kind,
            fc.Args.Select(a => RewriteExpr(a, module)).ToList()),
        CloseStmt c => new CloseStmt(c.FileNumbers.Select(e => RewriteExpr(e, module)).ToList()),
        PrintFileStmt p => new PrintFileStmt(RewriteExpr(p.FileNumber, module),
            p.Items.Select(i => (i.Value is null ? null : RewriteExpr(i.Value, module), i.Sep)).ToList(),
            p.IsWrite),
        InputFileStmt i => new InputFileStmt(RewriteExpr(i.FileNumber, module),
            i.Targets.Select(e => RewriteExpr(e, module)).ToList()),
        LineInputStmt l => new LineInputStmt(RewriteExpr(l.FileNumber, module),
            RewriteExpr(l.Target, module)),
        EraseStmt e => new EraseStmt(e.Targets.Select(x => RewriteExpr(x, module)).ToList()),
        RaiseEventStmt r => new RaiseEventStmt(r.Name,
            r.Args.Select(a => RewriteArg(a, module)).ToList()),
        RandomizeStmt r => new RandomizeStmt(
            r.Seed is null ? null : RewriteExpr(r.Seed, module)),
        UnloadStmt u => new UnloadStmt(RewriteExpr(u.Target, module)),
        ReDimStmt r => new ReDimStmt(r.Name,
            r.Bounds.Select(b => (b.Lower is null ? null : RewriteExpr(b.Lower, module),
                RewriteExpr(b.Upper, module))).ToList(), r.Preserve),
        _ => stmt,
    };

    private CaseCond RewriteCaseCond(CaseCond cond, ModuleAst module) => cond switch
    {
        CaseValue v => new CaseValue(RewriteExpr(v.Value, module)),
        CaseRange r => new CaseRange(RewriteExpr(r.From, module), RewriteExpr(r.To, module)),
        CaseIs i => new CaseIs(i.Op, RewriteExpr(i.Value, module)),
        _ => cond,
    };

    private CallArg RewriteArg(CallArg a, ModuleAst module) => a with
    {
        Value = a.Value is null ? null : RewriteExpr(a.Value, module),
    };

    private Expr RewriteExpr(Expr e, ModuleAst module) => e switch
    {
        NewExpr n => n with
        {
            Type = n.Type is null ? null : ResolveWrittenType(n.Type, module),
            Args = n.Args?.Select(a => RewriteArg(a, module)).ToList(),
        },
        TypeExpr t => new TypeExpr(ResolveWrittenType(t.Type, module)),
        MemberExpr m => new MemberExpr(
            m.Target is null ? null : RewriteExpr(m.Target, module), m.Name),
        CallExpr c => new CallExpr(RewriteExpr(c.Target, module),
            c.Args.Select(a => RewriteArg(a, module)).ToList()),
        BinaryExpr b => new BinaryExpr(b.Op,
            RewriteExpr(b.Left, module), RewriteExpr(b.Right, module)),
        UnaryExpr u => new UnaryExpr(u.Op, RewriteExpr(u.Operand, module)),
        _ => e,
    };

    private static Type ElementTypeOf(Type collection)
    {
        if (collection.IsArray) return collection.GetElementType()!;
        var iface = new[] { collection }.Concat(collection.GetInterfaces())
            .FirstOrDefault(i => i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return iface?.GetGenericArguments()[0] ?? typeof(object);
    }

    /// <summary>New &lt;type&gt;(args): class modules and ADODB/OCX as
    /// before; hybrid .NET types construct directly with the
    /// matching constructor (direct C# lowering, no reflection).</summary>
    private string GenNew(NewExpr n, Ctx ctx)
    {
        if (n.Type is { Kind: VbTypeKind.DotNet } dotNet)
        {
            var args = n.Args ?? new List<CallArg>();
            if (DotNetSystemType(dotNet) is { } systemType)
            {
                var ctor = SelectDotNetConstructor(systemType, args, ctx);
                var argCodes = ConvertDotNetArgs(ctor.GetParameters(), args, ctx, out _);
                return $"new {CsDotNetType(dotNet)}({string.Join(", ", argCodes)})";
            }
            // Generic argument is a project type: no reflection
            // surface exists yet, emit the direct constructor call.
            return $"new {CsDotNetType(dotNet)}({GenPlainArgs(
                new CallExpr(new NameExpr(n.TypeName), args), ctx)})";
        }
        if (n.Args is { Count: > 0 })
            throw new CompileException(
                $"New {n.TypeName}(...): constructor arguments are only " +
                "supported for .NET types (hybrid H1)");
        return string.Equals(n.TypeName, "Collection",
                StringComparison.OrdinalIgnoreCase)
            ? "new MuseVB.VBCollection()"
            : IsAdoType(n.TypeName)
            ? $"new {AdoCsName(n.TypeName)}()"
            : OcxWrapperTypeFor(n.TypeName) is { } ocxNew
            ? $"new {ocxNew}()"
            : IsClassType(n.TypeName) || IsFormType(n.TypeName)
            ? $"new {n.TypeName}()"
            : throw new CompileException($"New {n.TypeName}: no such class module");
    }

    private VbType InferStaticMember(Type staticType, string name)
    {
        var flags = System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Static;
        var prop = staticType.GetProperties(flags).FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (prop is not null) return MapHybridType(prop.PropertyType);
        var field = staticType.GetFields(flags).FirstOrDefault(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (field is not null) return MapHybridType(field.FieldType);
        var method = staticType.GetMethods(flags).FirstOrDefault(mi =>
            string.Equals(mi.Name, name, StringComparison.OrdinalIgnoreCase) &&
            mi.GetParameters().All(par => par.IsOptional));
        if (method is not null) return MapHybridType(method.ReturnType);
        throw new CompileException(
            $"Type '{staticType.FullName}' has no member '{name}' (VB6 error 438)");
    }
}
