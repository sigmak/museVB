using System.Globalization;
using System.Text;

namespace MuseVB.Compiler.ActiveX;

// ---------------------------------------------------------------------
// OCX wrapper generation (real hosting, 2026-12-13; full-feature
// audit same day): per coclass, a thin strongly-typed C# facade
// over MuseVB.WinForms.VbAxHost (controls) or MuseVB.WinForms.VbComObject
// (non-control helper coclasses), generated into the same
// generated-C# file musevbc writes to obj/.
//
// Full-feature rules (user directive: reference controls must
// expose ALL original features, no limiting):
//   * Hidden/restricted members ARE generated (EditorBrowsable
//     Never): VB6 hides them in the Object Browser but they stay
//     callable. Only true plumbing is not a facade member:
//     _NewEnum (-4) becomes GetEnumerator()/IEnumerable, and
//     vtable-only memids (>= 0x60000000, IUnknown/IDispatch) are
//     not dispatch-callable at all.
//   * Enum-typed slots use the generated C# enum (GenerateTypes
//     emits enums/constants/records once per library into
//     MuseVB.ActiveX.Generated.<Library>); SAFEARRAY slots are typed
//     arrays; dispatch slots typed by a non-control coclass of the
//     same library use that coclass's wrapper (Wrap/DispatchObject).
//   * Optional parameters: with a type-library default, a typed
//     C# optional with that literal; without one, `object x = null`
//     substituted with VbAxMissing.Value (VT_ERROR/
//     DISP_E_PARAMNOTFOUND) so IsMissing branches in the OCX see
//     a truly omitted argument, never 0/"".
//   * ParamArray flattens; ByRef (incl. arrays/enums) writes back;
//     indexed properties get get_/set_ plus a C# indexer when they
//     are the default property; put+putref properties also get a
//     set_<Name>Ref method (VB6 Let vs Set).
//   * Extender members (AxExtender.HostMembers: geometry twips,
//     Name/Index/Tab*, Enabled/Visible/Tag, Container/Parent,
//     ToolTipText, OLE BackColor/ForeColor/MousePointer,
//     Dock/Anchor) are container-provided and never dispatched.
//     Everything else the OCX declares — DataSource, hWnd, ... —
//     is generated.
//
// Parent wiring: call GenerateTypes(library) ONCE per library used
// (or GenerateLibrary), then Generate(library, coclass) per used
// coclass. Enum-typed members reference the GenerateTypes enums.
// Generate() also appends the coclass's early-bound interop
// interfaces (AxInteropGenerator: [ComImport] default + event
// IDispatch interfaces, AxImp pattern) after the facade, so the
// generated file a project compiles always carries both the
// late-binding facade and the early-bound contract.
// ---------------------------------------------------------------------

public static class AxWrapperGenerator
{
    public const string GeneratedNamespace = "MuseVB.ActiveX.Generated";

    /// <summary>Members the host provides with VB6 extender
    /// semantics (AxExtender is the single routing table); the
    /// facade does not regenerate them, so code access like
    /// fpSpread1.Height resolves to the host bounds in twips and
    /// is never dispatched to the OCX (2026-12-14: Height forwarded
    /// via IDispatch failed activation with DISP_E_UNKNOWNNAME).
    /// Everything else the OCX declares — DataSource, hWnd,
    /// ToolTipText is extender, ... — is generated.</summary>
    private static readonly HashSet<string> ExtenderMembers =
        new(AxExtender.HostMembers, StringComparer.OrdinalIgnoreCase);

    public static bool IsExtenderMember(string name) =>
        ExtenderMembers.Contains(name);

    /// <summary>C# class name for a control coclass wrapper.</summary>
    public static string ClassNameFor(AxCoClass coclass) =>
        EscapeIdentifier("Ax" + RawIdentifier(coclass.Name));

    /// <summary>C# class name for a non-control coclass wrapper
    /// (plain name, VB6 Dim x As Lib.Helper shape).</summary>
    public static string ComClassNameFor(AxCoClass coclass) =>
        SanitizeIdentifier(coclass.Name);

    public static string FullTypeNameFor(AxCoClass coclass) =>
        GeneratedNamespace + "." +
        (coclass.IsControl ? ClassNameFor(coclass)
                           : ComClassNameFor(coclass));

    /// <summary>Namespace holding a library's enums/constants/
    /// records: MuseVB.ActiveX.Generated.&lt;Library&gt;.</summary>
    public static string LibraryNamespaceFor(AxTypeLibrary library) =>
        GeneratedNamespace + "." +
        EscapeIdentifier(RawIdentifier(library.Name));

    /// <summary>Full C# name of a generated enum type.</summary>
    public static string EnumTypeNameFor(
        AxTypeLibrary library, string enumName) =>
        LibraryNamespaceFor(library) + "." +
        EscapeIdentifier(RawIdentifier(ShortName(enumName)));

    /// <summary>Full C# name of the library constants class (all
    /// module/interface constants and enum members, VB6-unqualified
    /// shape).</summary>
    public static string ConstantClassNameFor(AxTypeLibrary library) =>
        LibraryNamespaceFor(library) + ".Constants";

    public static string RecordTypeNameFor(
        AxTypeLibrary library, string recordName) =>
        LibraryNamespaceFor(library) + "." +
        EscapeIdentifier(RawIdentifier(ShortName(recordName)));

    private static string ShortName(string name) =>
        name[(name.LastIndexOf('.') + 1)..];

    /// <summary>Facade event member name: the OCX event name, unless
    /// it collides (after C# sanitization) with a generated
    /// property/method, an earlier event, a generated delegate
    /// type, or the wrapper class itself — then "Event" is
    /// appended until unique. Deterministic from the coclass
    /// alone so codegen event subscription (WinFormsCodeGen)
    /// resolves the same name the facade declares. fpSpr60
    /// setup compile (2026-12-15) died with a cascade of
    /// CS1001/CS1055 from one unsanitized/colliding generated
    /// identifier; every generated name now goes through
    /// RawIdentifier + EscapeIdentifier exactly once, at the
    /// final spelling.</summary>
    public static string EventMemberName(AxCoClass coclass, AxEvent ev)
    {
        var taken = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            RawIdentifier(ClassNameFor(coclass).TrimStart('@')),
            RawIdentifier(ComClassNameFor(coclass).TrimStart('@')),
        };
        foreach (var property in coclass.Props)
        {
            if (ExtenderMembers.Contains(property.Name)) continue;
            var raw = RawIdentifier(property.Name);
            taken.Add(raw);
            taken.Add("get_" + raw);
            taken.Add("set_" + raw);
            taken.Add("set_" + raw + "Ref");
        }
        foreach (var method in coclass.Meths)
        {
            if (IsPlumbing(method)) continue;
            if (coclass.IsControl &&
                ExtenderMembers.Contains(method.Name)) continue;
            taken.Add(RawIdentifier(
                MethodMemberName(coclass, method)));
        }
        foreach (var constant in coclass.Consts)
            taken.Add(RawIdentifier(constant.Name));
        foreach (var other in coclass.Evts)
        {
            if (ReferenceEquals(other, ev)) break;
            // Earlier events claim their member + delegate names;
            // a later event sanitizing to the same spelling
            // (Foo-Bar vs Foo_Bar) must not redeclare either.
            var earlier = RawIdentifier(other.Name);
            taken.Add(earlier);
            taken.Add(earlier + "Event");
            taken.Add(earlier + "EventHandler");
            taken.Add(earlier + "EventEventHandler");
        }
        var name = ev.Name;
        while (taken.Contains(RawIdentifier(name)) ||
               taken.Contains(RawIdentifier(name) + "EventHandler"))
            name += "Event";
        return name;
    }

    /// <summary>Generated C# name of a method: its name, or
    /// Name_Method when a property (or get_/set_ accessor), an
    /// event/delegate, a constant, or the wrapper class wins
    /// the plain (sanitized) name.</summary>
    public static string MethodMemberName(
        AxCoClass coclass, AxMethod method)
    {
        var raw = RawIdentifier(method.Name);
        var collides =
            raw.Equals(RawIdentifier(
                    ClassNameFor(coclass).TrimStart('@')),
                StringComparison.OrdinalIgnoreCase) ||
            raw.Equals(RawIdentifier(
                    ComClassNameFor(coclass).TrimStart('@')),
                StringComparison.OrdinalIgnoreCase) ||
            coclass.Props.Any(p =>
                !ExtenderMembers.Contains(p.Name) &&
                (RawIdentifier(p.Name).Equals(raw,
                     StringComparison.OrdinalIgnoreCase) ||
                 ("get_" + RawIdentifier(p.Name)).Equals(raw,
                     StringComparison.OrdinalIgnoreCase) ||
                 ("set_" + RawIdentifier(p.Name)).Equals(raw,
                     StringComparison.OrdinalIgnoreCase) ||
                 ("set_" + RawIdentifier(p.Name) + "Ref").Equals(
                     raw, StringComparison.OrdinalIgnoreCase))) ||
            coclass.Evts.Any(e =>
                RawIdentifier(e.Name).Equals(raw,
                    StringComparison.OrdinalIgnoreCase) ||
                (RawIdentifier(e.Name) + "EventHandler").Equals(
                    raw, StringComparison.OrdinalIgnoreCase)) ||
            coclass.Consts.Any(c =>
                RawIdentifier(c.Name).Equals(raw,
                    StringComparison.OrdinalIgnoreCase));
        return collides ? method.Name + "_Method" : method.Name;
    }

    /// <summary>True for members that are not dispatch-callable
    /// facade surface: _NewEnum (becomes GetEnumerator) and
    /// vtable-only IUnknown/IDispatch entries.</summary>
    public static bool IsPlumbing(AxMethod method) =>
        method.DispId == -4 || method.DispId >= 0x60000000;

    /// <summary>Resolved facade C# type for a slot in this library:
    /// generated enum, typed array, non-control coclass wrapper,
    /// or the scalar mapping. CodeGen must use this (not
    /// AxType.CSharpType) for event lambda parameters and .frm
    /// literals so they match the generated facade exactly.</summary>
    public static string CSharpTypeFor(
        AxTypeLibrary library, AxType type)
    {
        if (type.IsArray)
        {
            var element = type.ElementType is { } e && !e.IsArray
                ? CSharpTypeFor(library, e)
                : "object";
            return element + "[]";
        }
        if (type.EnumName is not null &&
            library.FindEnum(type.EnumName) is not null)
            return EnumTypeNameFor(library, type.EnumName);
        if (ResolveComClass(library, type) is { } com)
            return FullTypeNameFor(com);
        if (type.Kind == AxVarType.Variant &&
            type.ShortTypeName is { } recordName &&
            library.RecordDefs.Any(r => r.Name.Equals(recordName,
                StringComparison.OrdinalIgnoreCase)))
            return RecordTypeNameFor(library, recordName);
        return type.ScalarCSharpType;
    }

    /// <summary>CSharpTypeFor for a value slot (property,
    /// parameter, field): VT_EMPTY maps to void, which is only
    /// legal as a method return — a void-typed property or
    /// parameter in the typelib becomes object.</summary>
    internal static string SlotType(
        AxTypeLibrary library, AxType type)
    {
        var resolved = CSharpTypeFor(library, type);
        return resolved == "void" ? "object" : resolved;
    }

    /// <summary>The non-control coclass a dispatch/unknown slot is
    /// typed by, when the model carries it in this library. This is
    /// the single predicate behind CSharpTypeFor's wrapper typing:
    /// every slot it resolves must have its wrapper emitted, or the
    /// generated C# names a type that does not exist (fpSpread 8:
    /// event arguments typed fpDataObject / CTAppearance, helper
    /// coclasses nobody placed on a form or Dimmed, CS0234).
    /// Slots naming a control coclass, an interface, or a type from
    /// another library resolve to null and fall back to object.</summary>
    public static AxCoClass? ResolveComClass(
        AxTypeLibrary library, AxType type)
    {
        if (type.IsArray)
            return type.ElementType is { } element
                ? ResolveComClass(library, element)
                : null;
        if (type.Kind is not (AxVarType.Dispatch or
                              AxVarType.Unknown) ||
            type.ShortTypeName is not { } shortName)
            return null;
        return library.Classes.FirstOrDefault(c =>
            !c.IsControl && c.Name.Equals(shortName,
                StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Transitive closure of the non-control coclasses a
    /// coclass's generated facade/interop references: property and
    /// indexed-property types, method returns/parameters, event
    /// parameters, coclass constants, and recursively everything
    /// those helpers reference. The project code generator emits a
    /// wrapper for each of these alongside the used coclass, so
    /// generated code always compiles even when user code never
    /// names the helper types.</summary>
    public static IReadOnlyList<AxCoClass> ReferencedCoClasses(
        AxTypeLibrary library, AxCoClass coclass)
    {
        var result = new List<AxCoClass>();
        var seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase) { coclass.Name };
        var queue = new Queue<AxCoClass>();
        queue.Enqueue(coclass);
        while (queue.Count > 0)
        {
            foreach (var type in SlotTypes(queue.Dequeue()))
            {
                if (ResolveComClass(library, type) is { } com &&
                    seen.Add(com.Name))
                {
                    result.Add(com);
                    queue.Enqueue(com);
                }
            }
        }
        return result;
    }

    /// <summary>Non-control coclasses referenced by the library
    /// types GenerateTypes always emits (record fields, module and
    /// library constants), transitively closed like
    /// ReferencedCoClasses. Records/constants are emitted for every
    /// supplied library, so their helper references need wrappers
    /// even when no coclass of the library is used.</summary>
    public static IReadOnlyList<AxCoClass> ReferencedByTypes(
        AxTypeLibrary library)
    {
        var result = new List<AxCoClass>();
        var seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<AxCoClass>();
        void Consider(AxType? type)
        {
            if (type is not null &&
                ResolveComClass(library, type) is { } com &&
                seen.Add(com.Name))
            {
                result.Add(com);
                queue.Enqueue(com);
            }
        }
        foreach (var record in library.RecordDefs)
            foreach (var field in record.FieldList)
                Consider(field.Type);
        foreach (var constant in library.AllConstants)
            Consider(constant.Type);
        while (queue.Count > 0)
            foreach (var type in SlotTypes(queue.Dequeue()))
                Consider(type);
        return result;
    }

    /// <summary>Every typed slot a coclass facade can name.</summary>
    private static IEnumerable<AxType> SlotTypes(AxCoClass coclass)
    {
        foreach (var property in coclass.Props)
        {
            yield return property.Type;
            foreach (var index in property.Index)
                yield return index.Type;
        }
        foreach (var method in coclass.Meths)
        {
            yield return method.ReturnType;
            foreach (var param in method.Params)
                yield return param.Type;
        }
        foreach (var ev in coclass.Evts)
            foreach (var param in ev.Params)
                yield return param.Type;
        foreach (var constant in coclass.Consts)
            if (constant.Type is { } type)
                yield return type;
    }

    // ---- library types (enums / constants / records) -------------------

    /// <summary>Emit the library's enum definitions, constants
    /// (module classes + one Constants class with everything), and
    /// record structs. Call ONCE per library used; Generate()
    /// facades reference these types.</summary>
    public static string GenerateTypes(AxTypeLibrary library)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// ActiveX types for {library.Name} " +
                      "(enums, constants, records), generated " +
                      "from the type library.");
        sb.AppendLine($"namespace {LibraryNamespaceFor(library)}");
        sb.AppendLine("{");
        var typeNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase) { "Constants" };
        foreach (var enumDef in library.EnumDefs)
        {
            if (!typeNames.Add(RawIdentifier(enumDef.Name)))
                continue; // duplicate type name: first wins
            if (enumDef.Hidden || enumDef.Restricted)
                sb.AppendLine("    " + EditorBrowsableNever);
            sb.AppendLine(
                "    public enum " +
                EscapeIdentifier(RawIdentifier(enumDef.Name)));
            sb.AppendLine("    {");
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var member in enumDef.MemberList)
            {
                var raw = RawIdentifier(member.Name);
                var name = raw;
                if (!seen.Add(name))
                {
                    name = raw + "_" + member.Value;
                    var suffix = 2;
                    while (!seen.Add(name))
                        name = raw + "_" + member.Value +
                               "_" + suffix++;
                }
                sb.AppendLine(
                    $"        {EscapeIdentifier(name)} = " +
                    member.Value.ToString(
                        CultureInfo.InvariantCulture) + ",");
            }
            sb.AppendLine("    }");
            sb.AppendLine();
        }
        foreach (var record in library.RecordDefs)
        {
            if (!typeNames.Add(RawIdentifier(record.Name)))
                continue;
            sb.AppendLine("    public struct " +
                EscapeIdentifier(RawIdentifier(record.Name)));
            sb.AppendLine("    {");
            var seen = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var field in record.FieldList)
            {
                var raw = RawIdentifier(field.Name);
                // A field may not share the struct's name.
                if (raw.Equals(RawIdentifier(record.Name),
                        StringComparison.OrdinalIgnoreCase))
                    raw += "_Field";
                var name = raw;
                var suffix = 2;
                while (!seen.Add(name))
                    name = raw + "_" + suffix++;
                sb.AppendLine(
                    $"        public {SlotType(library, field.Type)} " +
                    $"{EscapeIdentifier(name)};");
            }
            sb.AppendLine("    }");
            sb.AppendLine();
        }
        foreach (var module in library.ModuleDefs)
        {
            var moduleName = RawIdentifier(module.Name);
            if (!typeNames.Add(moduleName))
            {
                moduleName += "_Module";
                var suffix = 2;
                while (!typeNames.Add(moduleName))
                    moduleName = RawIdentifier(module.Name) +
                        "_Module_" + suffix++;
            }
            sb.AppendLine("    public static class " +
                EscapeIdentifier(moduleName));
            sb.AppendLine("    {");
            GenConstants(sb, library, module.Consts, "        ",
                moduleName);
            sb.AppendLine("    }");
            sb.AppendLine();
        }
        sb.AppendLine("    public static class Constants");
        sb.AppendLine("    {");
        GenConstants(sb, library, library.AllConstants.ToList(),
            "        ", "Constants");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void GenConstants(StringBuilder sb,
        AxTypeLibrary library, IReadOnlyList<AxConstant> constants,
        string pad, string enclosingName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { enclosingName };
        foreach (var constant in constants)
        {
            var name = RawIdentifier(constant.Name);
            if (!seen.Add(name))
            {
                sb.AppendLine(pad + "// duplicate constant " +
                    $"{constant.Name} (first definition wins)");
                continue;
            }
            sb.AppendLine(pad + ConstantDeclaration(
                library, constant, EscapeIdentifier(name)));
        }
    }

    private static string ConstantDeclaration(AxTypeLibrary library,
        AxConstant constant, string name)
    {
        var type = constant.Type is { } t
            ? CSharpTypeFor(library, t)
            : constant.Value switch
            {
                string => "string",
                bool => "bool",
                double or float => "double",
                decimal => "decimal",
                DateTime => "System.DateTime",
                long => "long",
                _ => "int",
            };
        // Only scalar/string/enum types can be C# const; a
        // void/array/record-typed typelib constant degrades to
        // a static readonly object instead of not compiling.
        var constEligible = type is "string" or "bool" or "byte"
            or "short" or "ushort" or "int" or "uint" or "long"
            or "ulong" or "float" or "double" or "decimal" ||
            (constant.Type?.EnumName is not null &&
             library.FindEnum(constant.Type.EnumName) is not null);
        if (!constEligible && constant.Value is not null and
                not DateTime)
            return $"public static readonly object {name} = " +
                   $"{Literal(library, constant.Type, constant.Value)};";
        return constant.Value switch
        {
            null => $"public const object {name} = null;",
            DateTime date =>
                $"public static readonly System.DateTime {name} = " +
                $"new System.DateTime({date.Ticks}L);",
            _ when type == "object" =>
                $"public static readonly object {name} = " +
                $"{Literal(library, constant.Type, constant.Value)};",
            _ => $"public const {type} {name} = " +
                 $"{Literal(library, constant.Type, constant.Value)};",
        };
    }

    /// <summary>Types + every coclass wrapper of the library.</summary>
    public static string GenerateLibrary(AxTypeLibrary library)
    {
        var sb = new StringBuilder();
        sb.Append(GenerateTypes(library));
        foreach (var coclass in library.Classes)
            sb.Append(Generate(library, coclass));
        return sb.ToString();
    }

    // ---- coclass facade --------------------------------------------------

    /// <summary>Facade for one coclass (AxHost wrapper for
    /// controls, VbComObject wrapper for non-control coclasses)
    /// plus its early-bound interop interfaces
    /// (AxInteropGenerator), in one generated chunk.</summary>
    public static string Generate(AxTypeLibrary library,
        AxCoClass coclass) =>
        (coclass.IsControl
            ? GenerateControl(library, coclass)
            : GenerateComClass(library, coclass)) +
        AxInteropGenerator.Generate(library, coclass);

    public static string GenerateControl(AxTypeLibrary library,
        AxCoClass coclass) =>
        GenerateFacade(library, coclass, isControl: true);

    /// <summary>Plain COM wrapper for a non-control coclass
    /// (Dim x As New Lib.Class): creation by CLSID, typed members,
    /// events, Wrap() for dispatch results.</summary>
    public static string GenerateComClass(AxTypeLibrary library,
        AxCoClass coclass) =>
        GenerateFacade(library, coclass, isControl: false);

    private sealed record Ctx(
        AxTypeLibrary Library, AxCoClass CoClass, bool IsControl,
        string ClassName);

    private static string GenerateFacade(AxTypeLibrary library,
        AxCoClass coclass, bool isControl)
    {
        var className = isControl ? ClassNameFor(coclass)
                                  : ComClassNameFor(coclass);
        var ctx = new Ctx(library, coclass, isControl, className);
        var sb = new StringBuilder();
        sb.AppendLine($"// ActiveX wrapper for {library.Name}." +
                      $"{coclass.Name} (CLSID {coclass.Clsid:B}), " +
                      "generated from the type library.");
        sb.AppendLine($"namespace {GeneratedNamespace}");
        sb.AppendLine("{");
        var enumerable = coclass.Meths.Any(m => m.DispId == -4) &&
            !coclass.Meths.Any(m => m.Name.Equals("GetEnumerator",
                StringComparison.OrdinalIgnoreCase) && !IsPlumbing(m));
        var baseClass = isControl ? "MuseVB.WinForms.VbAxHost"
                                  : "MuseVB.WinForms.VbComObject";
        sb.AppendLine($"    public sealed class {className} : " +
                      baseClass +
                      (enumerable
                          ? ", System.Collections.IEnumerable" : ""));
        sb.AppendLine("    {");
        var eventIid = coclass.EventInterfaceId == Guid.Empty
            ? "null"
            : StrLit(coclass.EventInterfaceId.ToString("B"));
        // OCX file + bitness ride along so a made program on a
        // PC without the OCX can name the file and the matching
        // regsvr32 in its Korean missing-OCX message.
        var ocxBits = library.Bitness switch
        {
            AxBitness.X86 => 32,
            AxBitness.X64 or AxBitness.Arm64 => 64,
            _ => 0,
        };
        sb.AppendLine($"        public {className}() : base(" +
                      $"{StrLit(coclass.Clsid.ToString("B"))}, " +
                      $"{StrLit(library.Name + "." + coclass.Name)}, " +
                      $"{eventIid}, " +
                      $"{StrLit(library.Path ?? "")}, " +
                      $"{ocxBits}) {{ }}");
        if (!isControl)
        {
            sb.AppendLine($"        public {className}(object dispatch) " +
                          ": base(dispatch, " +
                          $"{StrLit(library.Name + "." + coclass.Name)}, " +
                          $"{eventIid}) {{ }}");
            sb.AppendLine($"        public static {className} Wrap(" +
                          "object? dispatch) => dispatch is null" +
                          $" ? null! : dispatch is {className} wrapped" +
                          " ? wrapped : " +
                          $"new {className}(dispatch);");
        }
        sb.AppendLine();

        // Sanitized-name ownership across member kinds: two
        // typelib names that sanitize to one C# spelling
        // (Foo-Bar / Foo_Bar, case variants) must not both
        // declare it. Properties win, then methods (overloads
        // among themselves are legal), then events (renamed
        // by EventMemberName), constants last.
        var memberNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            RawIdentifier(className.TrimStart('@')),
        };
        foreach (var constant in coclass.Consts)
        {
            var name = RawIdentifier(constant.Name);
            if (memberNames.Contains(name) ||
                coclass.Props.Any(pr =>
                    RawIdentifier(pr.Name) == name) ||
                coclass.Meths.Any(m => !IsPlumbing(m) &&
                    RawIdentifier(MethodMemberName(coclass, m))
                        == name) ||
                coclass.Evts.Any(e =>
                    RawIdentifier(EventMemberName(coclass, e))
                        == name ||
                    RawIdentifier(EventMemberName(coclass, e)) +
                        "EventHandler" == name))
                continue;
            memberNames.Add(name);
            sb.AppendLine("        " + ConstantDeclaration(
                library, constant, EscapeIdentifier(name)));
        }
        if (coclass.Consts.Count > 0) sb.AppendLine();

        var generated = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var property in coclass.Props)
        {
            if (isControl && ExtenderMembers.Contains(property.Name))
                continue;
            if (!generated.Add("P:" +
                    RawIdentifier(property.Name))) continue;
            var rawProp = RawIdentifier(property.Name);
            memberNames.Add(rawProp);
            memberNames.Add("get_" + rawProp);
            memberNames.Add("set_" + rawProp);
            memberNames.Add("set_" + rawProp + "Ref");
            GenProperty(sb, ctx, property);
        }
        foreach (var method in coclass.Meths)
        {
            if (IsPlumbing(method)) continue;
            if (isControl && ExtenderMembers.Contains(method.Name))
                continue;
            var signature = "M:" + RawIdentifier(
                    MethodMemberName(coclass, method)) +
                "(" + string.Join(",", method.Params.Select(p =>
                    (p.Type.ByRef ? "ref " : "") +
                    ParamType(ctx, p) +
                    (p.IsParamArray ? "[]" : ""))) + ")";
            if (!generated.Add(signature)) continue;
            GenMethod(sb, ctx, method);
        }
        if (enumerable)
        {
            sb.AppendLine("        public System.Collections." +
                          "IEnumerator GetEnumerator() => " +
                          (isControl ? "GetOcxEnumerator();"
                                     : "GetComEnumerator();"));
            sb.AppendLine();
        }
        var seenEvents = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var ev in coclass.Evts)
        {
            // Exact-name duplicates are one event declared by
            // two source interfaces; sanitized variants are
            // renamed apart by EventMemberName.
            if (!seenEvents.Add(ev.Name)) continue;
            GenEvent(sb, ctx, ev);
        }
        GenEventDispatch(sb, ctx);
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private const string EditorBrowsableNever =
        "[System.ComponentModel.EditorBrowsable(" +
        "System.ComponentModel.EditorBrowsableState.Never)]";

    // Every generated facade property carries this: the facade is
    // a Component (VbAxHost), so a public property without code-
    // serialization configuration is WFO1000 — an error in the
    // SDK deploy publish, while the normal Roslyn compile never
    // runs the WinForms analyzer and stays silent (F1Book/TTF16,
    // 2026-12-14). OCX state persists via .frm lines + the
    // OleObjectBlob, never via designer code serialization, so
    // Hidden is also the truthful setting.
    private const string SerializationHidden =
        "[System.ComponentModel.DesignerSerializationVisibility(" +
        "System.ComponentModel.DesignerSerializationVisibility" +
        ".Hidden)]";

    private static void GenHidden(StringBuilder sb, bool hidden,
        bool restricted)
    {
        if (hidden || restricted)
            sb.AppendLine("        " + EditorBrowsableNever);
    }

    // ---- properties ----------------------------------------------------

    private static void GenProperty(StringBuilder sb, Ctx ctx,
        AxProperty property)
    {
        var rawName = MemberName(ctx, property.Name);
        var name = EscapeIdentifier(rawName);
        var type = SlotType(ctx.Library, property.Type);
        var dispid = property.DispId.ToString(
            CultureInfo.InvariantCulture);
        GenHidden(sb, property.Hidden, property.Restricted);
        if (property.IsIndexed)
        {
            var indexParams = ParameterList(ctx, property.Index);
            var indexArgs = ArgList(ctx, property.Index);
            var indexHints = HintList(property.Index);
            if (property.CanGet)
            {
                sb.AppendLine(
                    $"        public {type} " +
                    $"{EscapeIdentifier("get_" + rawName)}" +
                    $"({indexParams}) =>");
                sb.AppendLine("            " + ConvertCall(ctx,
                    property.Type,
                    InvokeExpr(ctx, property.Name, dispid,
                        "PropertyGet",
                        $"new object?[] {{ {indexArgs} }}",
                        $"new int[] {{ {indexHints} }}")) + ";");
            }
            if (property.CanPut || property.CanPutRef)
            {
                var kind = property.CanPutRef && !property.CanPut
                    ? "PropertyPutRef" : "PropertyPut";
                var setterParams = ParameterList(ctx, property.Index,
                    forceRequired: true);
                var valueName = UniqueValueName(property.Index);
                sb.AppendLine(
                    $"        public void " +
                    $"{EscapeIdentifier("set_" + rawName)}" +
                    $"({setterParams}, {type} {valueName}) =>");
                sb.AppendLine("            " + InvokeExpr(ctx,
                    property.Name, dispid, kind,
                    $"new object?[] {{ {indexArgs}, {PassExpr(property.Type, valueName)} }}",
                    $"new int[] {{ {indexHints}, {Hint(property.Type)} }}") + ";");
                if (property.CanPut && property.CanPutRef)
                {
                    sb.AppendLine(
                        $"        public void " +
                        $"{EscapeIdentifier("set_" + rawName + "Ref")}" +
                        $"({setterParams}, {type} {valueName}) =>");
                    sb.AppendLine("            " + InvokeExpr(ctx,
                        property.Name, dispid, "PropertyPutRef",
                        $"new object?[] {{ {indexArgs}, {PassExpr(property.Type, valueName)} }}",
                        $"new int[] {{ {indexHints}, {Hint(property.Type)} }}") + ";");
                }
            }
            if (property.IsDefault && property.CanGet)
            {
                var indexNames = UniqueParamNames(property.Index);
                var indexerParams = string.Join(", ",
                    property.Index.Select((p, i) =>
                        SlotType(ctx.Library, p.Type) + " " +
                        indexNames[i]));
                var callArgs = string.Join(", ", indexNames);
                sb.AppendLine("        " + SerializationHidden);
                sb.AppendLine(
                    $"        public {type} this[{indexerParams}]");
                sb.AppendLine("        {");
                sb.AppendLine(
                    "            get => " +
                    EscapeIdentifier("get_" + rawName) +
                    $"({callArgs});");
                if (property.CanPut || property.CanPutRef)
                    sb.AppendLine(
                        "            set => " +
                        EscapeIdentifier("set_" + rawName) +
                        $"({callArgs}, value);");
                sb.AppendLine("        }");
            }
            sb.AppendLine();
            return;
        }

        var needsNew = ctx.IsControl && NeedsNew(property.Name);
        sb.AppendLine("        " + SerializationHidden);
        sb.AppendLine(
            $"        public {(needsNew ? "new " : "")}{type} {name}");
        sb.AppendLine("        {");
        if (property.CanGet)
            sb.AppendLine("            get => " + ConvertCall(ctx,
                property.Type, ctx.IsControl
                    ? $"GetOcxProperty({StrLit(property.Name)}, {dispid})"
                    : $"GetMemberByDispId({dispid})") + ";");
        if (property.CanPut || property.CanPutRef)
        {
            var kind = property.CanPutRef && !property.CanPut
                ? "PropertyPutRef" : "PropertyPut";
            sb.AppendLine("            set => " + (ctx.IsControl
                ? $"{(kind == "PropertyPutRef" ? "SetOcxPropertyRef" : "SetOcxProperty")}({StrLit(property.Name)}, {dispid}, {PassExpr(property.Type, "value")}, {Hint(property.Type)})"
                : InvokeExpr(ctx, property.Name, dispid, kind,
                    $"new object?[] {{ {PassExpr(property.Type, "value")} }}",
                    $"new int[] {{ {Hint(property.Type)} }}")) + ";");
        }
        sb.AppendLine("        }");
        if (property.CanPut && property.CanPutRef)
        {
            sb.AppendLine(
                "        public void " +
                EscapeIdentifier("set_" + rawName + "Ref") +
                $"({type} value) =>");
            sb.AppendLine("            " + (ctx.IsControl
                ? $"SetOcxPropertyRef({StrLit(property.Name)}, {dispid}, {PassExpr(property.Type, "value")}, {Hint(property.Type)})"
                : InvokeExpr(ctx, property.Name, dispid,
                    "PropertyPutRef",
                    $"new object?[] {{ {PassExpr(property.Type, "value")} }}",
                    $"new int[] {{ {Hint(property.Type)} }}")) + ";");
        }
        sb.AppendLine();
    }

    // ---- methods ---------------------------------------------------------

    private static void GenMethod(StringBuilder sb, Ctx ctx,
        AxMethod method)
    {
        var rawName = MemberName(ctx,
            MethodMemberName(ctx.CoClass, method));
        var name = EscapeIdentifier(rawName);
        var returnType = CSharpTypeFor(ctx.Library, method.ReturnType);
        var needsNew = ctx.IsControl && NeedsNew(method.Name) &&
            rawName == RawIdentifier(method.Name);
        GenHidden(sb, method.Hidden, method.Restricted);
        sb.AppendLine(
            $"        public {(needsNew ? "new " : "")}{returnType} {name}({ParameterList(ctx, method.Params)})");
        sb.AppendLine("        {");
        var paramArray = method.Params.LastOrDefault(
            p => p.IsParamArray);
        if (paramArray is not null)
        {
            var fixedParams = method.Params.Take(
                method.Params.Count - 1).ToList();
            sb.AppendLine(
                "            var __argsList = new " +
                "System.Collections.Generic.List<object?> { " +
                ArgList(ctx, fixedParams) + " };");
            sb.AppendLine(
                "            foreach (var __item in " +
                UniqueParamNames(method.Params)[^1] +
                ") __argsList.Add(__item);");
            sb.AppendLine(
                "            var __args = __argsList.ToArray();");
        }
        else
        {
            sb.AppendLine(
                $"            var __args = new object?[] {{ {ArgList(ctx, method.Params)} }};");
        }
        var hints = HintList(method.Params);
        var invoke = ctx.IsControl
            ? $"InvokeOcxMethod({StrLit(method.Name)}, " +
              $"{method.DispId.ToString(CultureInfo.InvariantCulture)}, " +
              $"new int[] {{ {hints} }}, __args)"
            : InvokeExpr(ctx, method.Name,
                method.DispId.ToString(CultureInfo.InvariantCulture),
                "Method", "__args", $"new int[] {{ {hints} }}");
        if (returnType == "void")
            sb.AppendLine($"            {invoke};");
        else
            sb.AppendLine("            var __result = " +
                ConvertCall(ctx, method.ReturnType, invoke) + ";");
        for (var i = 0; i < method.Params.Count; i++)
        {
            var param = method.Params[i];
            if (!param.Type.ByRef || param.IsParamArray) continue;
            sb.AppendLine(
                $"            {UniqueParamNames(method.Params)[i]} = " +
                ConvertCall(ctx, param.Type, $"__args[{i}]") + ";");
        }
        if (returnType != "void")
            sb.AppendLine("            return __result;");
        sb.AppendLine("        }");
        sb.AppendLine();
    }

    private static string InvokeExpr(Ctx ctx, string name,
        string dispid, string kind, string args, string hints) =>
        ctx.IsControl
            ? $"InvokeMember({StrLit(name)}, {dispid}, " +
              $"MuseVB.WinForms.VbAxInvokeKind.{kind}, {args}, {hints})"
            : $"InvokeMember(\"\", {dispid}, " +
              $"MuseVB.WinForms.VbAxInvokeKind.{kind}, {args}, {hints})";

    // ---- events ------------------------------------------------------------

    private static void GenEvent(StringBuilder sb, Ctx ctx,
        AxEvent ev)
    {
        var member = EventMemberName(ctx.CoClass, ev);
        var delegateName = EscapeIdentifier(
            RawIdentifier(member) + "EventHandler");
        var paramNames = UniqueParamNames(ev.Params);
        var parameters = string.Join(", ", ev.Params.Select((p, i) =>
            (p.Type.ByRef ? "ref " : "") +
            SlotType(ctx.Library, p.Type) + " " +
            paramNames[i]));
        GenHidden(sb, ev.Hidden, ev.Restricted);
        sb.AppendLine(
            $"        public delegate void {delegateName}({parameters});");
        var needsNew = ctx.IsControl && NeedsNew(member);
        GenHidden(sb, ev.Hidden, ev.Restricted);
        sb.AppendLine(
            $"        public {(needsNew ? "new " : "")}event {delegateName}? {EscapeIdentifier(RawIdentifier(member))};");
        sb.AppendLine();
    }

    private static void GenEventDispatch(StringBuilder sb, Ctx ctx)
    {
        if (ctx.CoClass.Evts.Count == 0) return;
        var overrideName = ctx.IsControl ? "OnOcxEvent" : "OnComEvent";
        sb.AppendLine(
            $"        protected override object?[]? {overrideName}(int dispid, object?[] args)");
        sb.AppendLine("        {");
        sb.AppendLine("            switch (dispid)");
        sb.AppendLine("            {");
        var seen = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var group in ctx.CoClass.Evts
                     .Where(e => seen.Add(e.Name))
                     .GroupBy(e => e.DispId))
        {
            sb.AppendLine(
                $"                case {group.Key.ToString(CultureInfo.InvariantCulture)}: // {string.Join(", ", group.Select(e => e.Name))}");
            foreach (var ev in group)
            {
                var member = EscapeIdentifier(RawIdentifier(
                    EventMemberName(ctx.CoClass, ev)));
                sb.AppendLine($"                    if ({member} is not null)");
                sb.AppendLine("                    {");
                for (var i = 0; i < ev.Params.Count; i++)
                {
                    var param = ev.Params[i];
                    sb.AppendLine(
                        $"                        var __p{i} = " +
                        ConvertCall(ctx, param.Type,
                            $"args.Length > {i} ? args[{i}] : null") +
                        ";");
                }
                var callArgs = string.Join(", ",
                    ev.Params.Select((p, i) =>
                        (p.Type.ByRef ? "ref " : "") + $"__p{i}"));
                sb.AppendLine(
                    $"                        {member}({callArgs});");
                if (ev.Params.Any(p => p.Type.ByRef))
                {
                    for (var i = 0; i < ev.Params.Count; i++)
                        if (ev.Params[i].Type.ByRef)
                            sb.AppendLine(
                                $"                        if (args.Length > {i}) args[{i}] = {PassExpr(ev.Params[i].Type, $"__p{i}")};");
                    sb.AppendLine("                        return args;");
                }
                sb.AppendLine("                    }");
            }
            sb.AppendLine("                    break;");
        }
        sb.AppendLine("            }");
        sb.AppendLine("            return null;");
        sb.AppendLine("        }");
    }

    // ---- parameter / argument shaping -------------------------------------

    /// <summary>Generated parameter type: ParamArray element,
    /// object for optional-without-default (Missing semantics) and
    /// for optional defaults C# cannot express as a constant
    /// (Date/Variant), else the resolved facade type.</summary>
    private static string ParamType(Ctx ctx, AxParameter param)
    {
        if (param.IsParamArray)
            return SlotType(ctx.Library,
                param.Type.ElementType ?? AxType.Variant);
        if (param.Type.ByRef)
            return SlotType(ctx.Library, param.Type);
        if (param.Optional && !param.HasDefault)
            return "object";
        if (param.Optional && param.HasDefault &&
            !IsConstDefault(ctx, param))
            return "object";
        return SlotType(ctx.Library, param.Type);
    }

    private static bool IsConstDefault(Ctx ctx, AxParameter param)
    {
        if (param.Type.IsArray) return false;
        if (param.Type.EnumName is not null &&
            ctx.Library.FindEnum(param.Type.EnumName) is not null)
            return param.DefaultValue is not null;
        if (CSharpTypeFor(ctx.Library, param.Type) == "object")
            return param.DefaultValue is null;
        return param.DefaultValue switch
        {
            string or bool or byte or short or ushort or int or
            uint or long or float or double or decimal => true,
            null => true,
            _ => false,
        };
    }

    private static string ParameterList(Ctx ctx,
        IReadOnlyList<AxParameter> parameters,
        bool forceRequired = false)
    {
        // C# optionals must trail required parameters: an
        // optional index parameter before the setter's required
        // value (or any typelib optional before a required one)
        // renders as required typed instead of not compiling.
        var lastRequired = -1;
        for (var i = 0; i < parameters.Count; i++)
            if (!parameters[i].Optional &&
                !parameters[i].IsParamArray)
                lastRequired = i;
        var names = UniqueParamNames(parameters);
        return string.Join(", ", parameters.Select((p, i) =>
        {
            if (p.IsParamArray)
                return $"params {ParamType(ctx, p)}[] {names[i]}";
            if (p.Type.ByRef)
                return $"ref {ParamType(ctx, p)} {names[i]}";
            if (!p.Optional || forceRequired || i < lastRequired)
                return $"{SlotType(ctx.Library, p.Type)} {names[i]}";
            return IsConstDefault(ctx, p) && p.HasDefault
                ? $"{ParamType(ctx, p)} {names[i]} = " +
                  Literal(ctx.Library, p.Type, p.DefaultValue)
                : $"object {names[i]} = null";
        }));
    }

    /// <summary>Argument expression placed in the dispatch args
    /// array: Missing substitution for omitted optional-no-default,
    /// default substitution for non-const defaults.</summary>
    private static string ArgExpr(Ctx ctx, AxParameter param,
        string name)
    {
        if (param.IsParamArray || param.Type.ByRef)
            return PassExpr(param.Type, name);
        if (param.Optional && !param.HasDefault)
            return $"{name} ?? MuseVB.WinForms.VbAxMissing.Value";
        if (param.Optional && param.HasDefault &&
            !IsConstDefault(ctx, param))
            return $"{name} ?? " +
                   Literal(ctx.Library, param.Type,
                       param.DefaultValue);
        return PassExpr(param.Type, name);
    }

    private static string ArgList(Ctx ctx,
        IReadOnlyList<AxParameter> parameters)
    {
        var names = UniqueParamNames(parameters);
        return string.Join(", ", parameters
            .Select((p, i) => (p, i))
            .Where(x => !x.p.IsParamArray)
            .Select(x => ArgExpr(ctx, x.p, names[x.i])));
    }

    /// <summary>Value as handed to dispatch. Enum/array/wrapper
    /// values pass as-is: the host marshals enums to VT_I4,
    /// arrays to SAFEARRAY, and unwraps VbComObject.</summary>
    private static string PassExpr(AxType type, string expr) => expr;

    private static int Hint(AxType type)
    {
        var kind = type.IsArray
            ? (int)(type.ElementType?.Kind ?? AxVarType.Variant)
            : (int)type.Kind;
        return kind |
               (type.ByRef ? 0x4000 : 0) |
               (type.IsArray ? 0x2000 : 0);
    }

    private static string HintList(
        IReadOnlyList<AxParameter> parameters) =>
        string.Join(", ", parameters
            .Where(p => !p.IsParamArray)
            .Select(p => Hint(p.Type).ToString(
                CultureInfo.InvariantCulture)));

    /// <summary>Conversion of a boxed dispatch result to the facade
    /// type (enum cast, typed array, coclass Wrap, scalar).</summary>
    private static string ConvertCall(Ctx ctx, AxType type,
        string expr)
    {
        var resolved = CSharpTypeFor(ctx.Library, type);
        if (type.IsArray)
        {
            var element = type.ElementType ?? AxType.Variant;
            var elementType = CSharpTypeFor(ctx.Library, element);
            if (elementType == "object")
                return $"MuseVB.WinForms.VbAxConvert.ToObjectArray({expr})";
            return $"MuseVB.WinForms.VbAxConvert.ToArray<{elementType}>({expr}, __v => {ConvertCall(ctx, element, "__v")})";
        }
        if (type.EnumName is not null &&
            ctx.Library.FindEnum(type.EnumName) is not null)
            return $"({resolved})MuseVB.WinForms.VbAxConvert.ToInt32({expr})";
        if (resolved != type.ScalarCSharpType &&
            type.Kind is AxVarType.Dispatch or AxVarType.Unknown)
            return $"{resolved}.Wrap({expr})";
        return resolved switch
        {
            "int" => $"MuseVB.WinForms.VbAxConvert.ToInt32({expr})",
            "long" => $"MuseVB.WinForms.VbAxConvert.ToInt64({expr})",
            "double" => $"MuseVB.WinForms.VbAxConvert.ToDouble({expr})",
            "bool" => $"MuseVB.WinForms.VbAxConvert.ToBoolean({expr})",
            "string" => $"MuseVB.WinForms.VbAxConvert.ToStringValue({expr})",
            "System.DateTime" =>
                $"MuseVB.WinForms.VbAxConvert.ToDateTime({expr})",
            "decimal" => $"MuseVB.WinForms.VbAxConvert.ToDecimal({expr})",
            _ => expr,
        };
    }

    /// <summary>C# literal for a default/constant value in the
    /// slot's facade type (enum member name when it matches).</summary>
    public static string Literal(AxTypeLibrary library, AxType? type,
        object? value)
    {
        if (value is null)
            return type is { IsArray: true }
                ? $"System.Array.Empty<{CSharpTypeFor(library, type.ElementType ?? AxType.Variant)}>()"
                : "null";
        if (type?.EnumName is { } enumName &&
            library.FindEnum(enumName) is { } enumDef)
        {
            var intValue = Convert.ToInt32(value,
                CultureInfo.InvariantCulture);
            var member = enumDef.MemberList.FirstOrDefault(
                m => m.Value == intValue);
            return member is not null
                ? EnumTypeNameFor(library, enumName) + "." +
                  SanitizeIdentifier(member.Name)
                : $"({EnumTypeNameFor(library, enumName)})" +
                  intValue.ToString(CultureInfo.InvariantCulture);
        }
        return value switch
        {
            string text => StrLit(text),
            bool flag => flag ? "true" : "false",
            float number => float.IsNaN(number)
                ? "float.NaN"
                : float.IsPositiveInfinity(number)
                    ? "float.PositiveInfinity"
                    : float.IsNegativeInfinity(number)
                        ? "float.NegativeInfinity"
                        : number.ToString("R",
                            CultureInfo.InvariantCulture) + "f",
            double number => double.IsNaN(number)
                ? "double.NaN"
                : double.IsPositiveInfinity(number)
                    ? "double.PositiveInfinity"
                    : double.IsNegativeInfinity(number)
                        ? "double.NegativeInfinity"
                        : number.ToString("R",
                            CultureInfo.InvariantCulture),
            decimal number => number.ToString(
                CultureInfo.InvariantCulture) + "m",
            DateTime date =>
                $"new System.DateTime({date.Ticks}L)",
            byte or short or ushort or int =>
                Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture),
            uint number => number.ToString(
                CultureInfo.InvariantCulture) + "u",
            long number => number.ToString(
                CultureInfo.InvariantCulture) + "L",
            ulong number => number.ToString(
                CultureInfo.InvariantCulture) + "UL",
            _ => StrLit(value.ToString() ?? ""),
        };
    }

    // ---- names ---------------------------------------------------------------

    /// <summary>Names that already exist on Control/VbAxHost and
    /// must be hidden with `new` when the OCX redefines them.</summary>
    private static readonly HashSet<string> BaseMembers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Text", "Caption", "Font", "Click", "DoubleClick",
            "DblClick", "MouseDown", "MouseUp", "MouseMove",
            "KeyDown", "KeyUp", "KeyPress", "GotFocus", "LostFocus",
            "Resize", "Paint", "Refresh", "SetFocus", "Move",
            "ZOrder", "Show", "Hide", "Focus", "Dispose", "Site",
            "Cursor", "ContextMenuStrip", "BackgroundImage",
            "AllowDrop", "AutoSize", "BorderStyle",
            "CausesValidation", "RightToLeft", "Parent",
            "ClientSize", "Location", "Size", "Bounds", "Controls",
            "Handle", "IsHandleCreated", "Invoke", "BeginInvoke",
            "CreateControl", "Update", "Invalidate", "Select",
            "GetOcx", "OcxState", "ContainingControl", "EditMode",
            "Index", "OcxTypeName", "Clsid", "OcxLicenseKey",
            "OcxFilePath", "OcxExpectedBitnessBits",
            "OcxActivationFailed", "OcxActivationFailureMessage",
            "AmbientUserMode", "AmbientLocaleId",
            "AmbientDisplayName", "AmbientBackColor",
            "AmbientForeColor", "AmbientFont",
            "AmbientSupportsMnemonics", "AmbientMessageReflect",
            "OcxPropertyChanged", "OcxDiagnostic", "OcxApplyFailed",
            "FreezeOcxEventScope", "SuppressOcxPropertyNotify",
            "OcxFreezeDepth", "HasOcxPropertyPages",
            "ShowPropertyPages", "GetPropertyPageClsids",
            "GetOcxProperty", "SetOcxProperty", "SetOcxPropertyRef",
            "InvokeOcxMethod", "TryGetOcxProperty",
            "TrySetOcxProperty", "EnsureOcx", "LoadOcxBlob",
            "SaveOcxBlob", "TryCaptureVendorState",
            "SetOcxFont", "GetOcxFont",
            "SetOcxPicture", "CallMember", "GetMember",
            "SetMember", "HasMember", "GetDispId",
            "NotifyAmbientPropertyChange", "FreezeOcxEvents",
            "GetOcxEnumerator", "OcxEventReceived", "DataBindings",
            "AccessibilityObject", "AccessibleName", "Region",
            "Margin", "Padding", "MinimumSize", "MaximumSize",
            "AutoScrollOffset", "UseWaitCursor",
        };

    private static bool NeedsNew(string name) =>
        BaseMembers.Contains(name);

    /// <summary>Raw (unescaped) member name; callers escape
    /// the final spelling (get_/set_ prefixes included).</summary>
    private static string MemberName(Ctx ctx, string name)
    {
        var raw = RawIdentifier(name);
        return raw.Equals(
                RawIdentifier(ctx.ClassName.TrimStart('@')),
                StringComparison.OrdinalIgnoreCase)
            ? raw + "_" : raw;
    }

    /// <summary>Unique generated parameter names for one
    /// signature: duplicates after sanitization/lowering
    /// (Value/value, Foo-Bar/Foo_Bar) get _2, _3...; names
    /// colliding with generated locals are renamed too.
    /// Every site that declares or references the parameters
    /// must use this same list.</summary>
    internal static IReadOnlyList<string> UniqueParamNames(
        IReadOnlyList<AxParameter> parameters)
    {
        var used = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "__args", "__argsList", "__result", "__item", "__v",
        };
        var result = new List<string>();
        foreach (var param in parameters)
        {
            var raw = RawParamName(param.Name);
            var name = raw;
            var suffix = 2;
            while (!used.Add(name))
                name = raw + "_" + suffix++;
            result.Add(EscapeIdentifier(name));
        }
        return result;
    }

    private static string UniqueValueName(
        IReadOnlyList<AxParameter> index)
    {
        var used = new HashSet<string>(
            UniqueParamNames(index).Select(
                n => n.TrimStart('@')),
            StringComparer.OrdinalIgnoreCase);
        var name = "value";
        var suffix = 2;
        while (!used.Add(name))
            name = "value_" + suffix++;
        return name;
    }

    private static readonly HashSet<string> CSharpKeywords = new()
    {
        "abstract", "as", "base", "bool", "break", "byte", "case",
        "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit",
        "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out",
        "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct",
        "switch", "this", "throw", "true", "try", "typeof", "uint",
        "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while",
    };

    /// <summary>Final C# spelling of a typelib name. Apply
    /// ONLY to the complete identifier: concatenating a
    /// prefix/suffix onto an escaped keyword ("get_" +
    /// "@event", "@event" + "EventHandler", "Ax" + "@class")
    /// is not valid C# — that shape is the prime suspect in
    /// the fpSpr60 CS1001 cascade (2026-12-15). Build with
    /// RawIdentifier, escape once at the end.</summary>
    public static string SanitizeIdentifier(string name) =>
        EscapeIdentifier(RawIdentifier(name));

    internal static string RawIdentifier(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_'
                ? ch : '_');
        var result = sb.ToString();
        if (result.Length == 0 || char.IsDigit(result[0]))
            result = "_" + result;
        return result;
    }

    internal static string EscapeIdentifier(string raw) =>
        CSharpKeywords.Contains(raw) ? "@" + raw : raw;

    private static string RawParamName(string name)
    {
        var raw = RawIdentifier(
            name.Length == 0 ? "arg" : name);
        if (raw.Length > 1 && char.IsUpper(raw[0]) &&
            char.IsLower(raw[1]))
            raw = char.ToLowerInvariant(raw[0]) + raw[1..];
        // Lowering can CREATE a keyword (Event -> event,
        // Ref -> ref): escape happens in UniqueParamNames.
        return raw;
    }

    private static string StrLit(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in value)
            sb.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                _ when char.IsControl(ch) =>
                    "\\u" + ((int)ch).ToString("x4",
                        CultureInfo.InvariantCulture),
                _ => ch.ToString(),
            });
        return sb.Append('"').ToString();
    }
}
