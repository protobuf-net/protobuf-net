#nullable enable
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using ProtoBuf.BuildTools.Internal;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace ProtoBuf.BuildTools.Analyzers
{
    /// <summary>
    /// Reports common usage errors in code that uses protobuf-net
    /// </summary>
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    [SuppressMessage("AnalyzerReferenceCodeFix", "RS1022", Justification = "Its fine to reference codeFix implementations from analyzer directly: https://github.com/dotnet/roslyn-analyzers/issues/5341")]
    public class DataContractAnalyzer : DiagnosticAnalyzer
    {
        internal static readonly DiagnosticDescriptor InvalidFieldNumber = new(
            id: "PBN0001",
            title: nameof(DataContractAnalyzer) + "." + nameof(InvalidFieldNumber),
            messageFormat: "The specified field number {0} is invalid; the valid range is 1-536870911, omitting 19000-19999.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor MemberNotFound = new(
            id: "PBN0002",
            title: nameof(DataContractAnalyzer) + "." + nameof(MemberNotFound),
            messageFormat: "The specified type member '{0}' could not be resolved.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DuplicateFieldNumber = new(
            id: "PBN0003",
            title: nameof(DataContractAnalyzer) + "." + nameof(DuplicateFieldNumber),
            messageFormat: "The specified field number {0} is duplicated; field numbers must be unique between all declared members and includes on a single type.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ReservedFieldName = new(
            id: "PBN0004",
            title: nameof(DataContractAnalyzer) + "." + nameof(ReservedFieldName),
            messageFormat: "The specified field name '{0}' is explicitly reserved.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ReservedFieldNumber = new(
            id: "PBN0005",
            title: nameof(DataContractAnalyzer) + "." + nameof(ReservedFieldNumber),
            messageFormat: "The specified field number {0} is explicitly reserved.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DuplicateFieldName = new(
            id: "PBN0006",
            title: nameof(DataContractAnalyzer) + "." + nameof(DuplicateFieldName),
            messageFormat: "The specified field name '{0}' is duplicated; field names should be unique between all declared members on a single type.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DuplicateReservation = new(
            id: "PBN0007",
            title: nameof(DataContractAnalyzer) + "." + nameof(DuplicateReservation),
            messageFormat: "The reservations {0} and {1} overlap each-other.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true);

                    // Warning, not Error: MetaType *defines* the resolution - the first declaration to pin a
            // tag wins - so this is "you probably did not mean this", not "this is broken".
            // Partial.input.cs suppresses it precisely in order to pin that precedence, which is
            // evidence enough that the shape has defined behaviour.
internal static readonly DiagnosticDescriptor DuplicateMemberName = new(
            id: "PBN0008",
            title: nameof(DataContractAnalyzer) + "." + nameof(DuplicateMemberName),
            messageFormat: "The underlying member '{0}' is described multiple times.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ShouldBeProtoContract = new(
            id: "PBN0009",
            title: nameof(DataContractAnalyzer) + "." + nameof(ShouldBeProtoContract),
            messageFormat: "The type is not marked as a proto-contract; additional annotations will be ignored.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

                    // Warning, not Error: [ProtoPartialIgnore] wins over everything, including a [ProtoMember]
            // the member declares itself (ApplyDefaultBehaviour tests it first). Deterministic, and
            // pinned by Partial.input.cs - so a contradiction worth flagging, not a build break.
internal static readonly DiagnosticDescriptor DeclaredAndIgnored = new(
            id: "PBN0010",
            title: nameof(DataContractAnalyzer) + "." + nameof(DeclaredAndIgnored),
            messageFormat: "The member '{0}' is marked to be ignored; additional annotations will be ignored.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DuplicateInclude = new(
            id: "PBN0011",
            title: nameof(DataContractAnalyzer) + "." + nameof(DuplicateInclude),
            messageFormat: "The type '{0}' is declared as an include multiple times.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor IncludeNonDerived = new(
            id: "PBN0012",
            title: nameof(DataContractAnalyzer) + "." + nameof(IncludeNonDerived),
            messageFormat: "The type '{0}' is declared as an include, but is not a direct sub-type.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);


        internal static readonly DiagnosticDescriptor IncludeNotDeclared = new(
            id: "PBN0013",
            title: nameof(DataContractAnalyzer) + "." + nameof(IncludeNotDeclared),
            messageFormat: "The base-type '{0}' is a proto-contract, but does not declare '{1}' as a sub-type; use [" + nameof(ProtoIncludeAttribute) + "], or [ProtoSubType] where '{0}' cannot name '{1}', or set " + nameof(ProtoContractAttribute.IgnoreUnknownSubTypes) + ".",
            helpLinkUri: "https://docs.protobuf-net.dev/rules/PBN0013",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor SubTypeShouldBeProtoContract = new(
            id: "PBN0014",
            title: nameof(DataContractAnalyzer) + "." + nameof(SubTypeShouldBeProtoContract),
            messageFormat: "The base-type '{0}' is a proto-contract and the " + nameof(ProtoContractAttribute.IgnoreUnknownSubTypes) + " flag is not set; '{1}' should also be a proto-contract.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ConstructorMissing = new(
            id: "PBN0015",
            title: nameof(DataContractAnalyzer) + "." + nameof(ConstructorMissing),
            messageFormat: "There is no suitable (parameterless) constructor available for the proto-contract, and the " + nameof(ProtoContractAttribute.SkipConstructor) + " flag is not set.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor MissingCompatibilityLevel = new(
            id: "PBN0016",
            title: nameof(DataContractAnalyzer) + "." + nameof(MissingCompatibilityLevel),
            messageFormat: "It is recommended to declare a module or assembly level " + nameof(CompatibilityLevel) + " (or declare it for each contract type); new projects should use the highest currently available - old projects should use " + nameof(CompatibilityLevel.Level200) + " unless fully considered.",
            helpLinkUri: "https://docs.protobuf-net.dev/compatibilitylevel",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor EnumValueRedundant = new(
            id: "PBN0017",
            title: nameof(DataContractAnalyzer) + "." + nameof(EnumValueRedundant),
            messageFormat: "This " + nameof(ProtoEnumAttribute) + "." + nameof(ProtoEnumAttribute.Value) + " declaration is redundant; it is recommended to omit it.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor EnumValueNotSupported = new(
            id: "PBN0018",
            title: nameof(DataContractAnalyzer) + "." + nameof(EnumValueNotSupported),
            messageFormat: "This " + nameof(ProtoEnumAttribute) + "." + nameof(ProtoEnumAttribute.Value) + " declaration conflicts with the underlying value; this scenario is not supported from protobuf-net v3 onwards.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor EnumNameRedundant = new(
            id: "PBN0019",
            title: nameof(DataContractAnalyzer) + "." + nameof(EnumNameRedundant),
            messageFormat: "This " + nameof(ProtoEnumAttribute) + "." + nameof(ProtoEnumAttribute.Name) + " declaration is redundant; it is recommended to omit it.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor ShouldDeclareDefault = new(
            id: "PBN0020",
            title: nameof(DataContractAnalyzer) + "." + nameof(ShouldDeclareDefault),
            messageFormat: "Field '{0}' should use [DefaultValue({1})] to ensure its value is sent since it's initialized to a non-default value.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor ShouldUpdateDefault = new(
            id: "PBN0021",
            title: nameof(DataContractAnalyzer) + "." + nameof(ShouldUpdateDefault),
            messageFormat: "Field '{0}' should update [DefaultValue({1})] attribute usage to ensure the same value is being assigned to both 'type member' and '[DefaultValue]' attribute.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor ShouldDeclareIsRequired = new(
            id: "PBN0022",
            title: nameof(DataContractAnalyzer) + "." + nameof(ShouldDeclareIsRequired),
            messageFormat: "Field '{0}' should use [ProtoMember(..., IsRequired=true)] to ensure its value is passed since it's initialized to a non-default value.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor DeclaredDefaultCannotRoundTrip = new(
            id: "PBN0024",
            title: nameof(DataContractAnalyzer) + "." + nameof(DeclaredDefaultCannotRoundTrip),
            messageFormat: "Field '{0}' declares [DefaultValue] but nothing initializes it to that value; a member equal to its declared default is not written, so the value is lost on the receiving end.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor DeclaredDefaultIgnored = new(
            id: "PBN0025",
            title: nameof(DataContractAnalyzer) + "." + nameof(DeclaredDefaultIgnored),
            messageFormat: "Field '{0}' declares [DefaultValue], but protobuf-net will not apply it: {1}.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor DeclaredDefaultUnderSkipConstructor = new(
            id: "PBN0026",
            title: nameof(DataContractAnalyzer) + "." + nameof(DeclaredDefaultUnderSkipConstructor),
            messageFormat: "SkipConstructor means no constructor or field initializer runs on deserialize, so nothing can restore a declared default; {0} will not round-trip.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://stackoverflow.com/a/3162253/1882616");

        internal static readonly DiagnosticDescriptor ProtoContractOnInterface = new(
            id: "PBN0023",
            title: nameof(DataContractAnalyzer) + "." + nameof(ProtoContractOnInterface),
            messageFormat: "The proto-contract '{0}' is an interface; this is supported but not recommended. Each implementation is serialized as a sub-type layer, so a member declared on both the interface and the implementing type is written twice - consider an abstract base class, or declaring the members only on the implementations.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor DataFormatDeclarationCannotMatch = new(
            id: "PBN0031",
            title: nameof(DataContractAnalyzer) + "." + nameof(DataFormatDeclarationCannotMatch),
            messageFormat: "[ProtoDataFormat(typeof({0}), ...)] can never apply to anything: the default is keyed on the {1}, so this declaration is silently ignored - use typeof({2}) instead.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        internal static readonly DiagnosticDescriptor BytesAppendByDefault = new(
            id: "PBN0027",
            title: nameof(DataContractAnalyzer) + "." + nameof(BytesAppendByDefault),
            messageFormat: "Bytes member '{0}' does not state OverwriteList; if the field occurs more than once in a payload, protobuf-net appends each occurrence, where other protobuf implementations keep only the last - and appending costs time quadratic in the number of occurrences. Set OverwriteList = true to keep the last value, or OverwriteList = false to keep appending.",
            category: Literals.CategoryUsage,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: "https://docs.protobuf-net.dev/rules/PBN0027");

        private static readonly ImmutableArray<DiagnosticDescriptor> s_SupportedDiagnostics = Utils.GetDeclared(typeof(DataContractAnalyzer));

        /// <inheritdoc/>
        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => s_SupportedDiagnostics;

        private static readonly ImmutableArray<SyntaxKind> s_syntaxKinds =
            ImmutableArray.Create(SyntaxKind.ClassDeclaration, SyntaxKind.StructDeclaration, SyntaxKind.EnumDeclaration
                // the type switch has always handled TypeKind.Interface; it was simply never reached
                , SyntaxKind.InterfaceDeclaration
#if !PLAT_NO_RECORDS
                , SyntaxKind.RecordDeclaration
#endif
                );

        /// <inheritdoc/>
        /// <summary>
        /// The <c>[ProtoSubType]</c> links declared in a compilation: sub-types linked to their base
        /// out-of-band, rather than by a <c>[ProtoInclude]</c> on the base.
        /// </summary>
        /// <remarks>
        /// All three declaration sites are covered - assembly, module, and any type, which is what
        /// reaches a declaration made on a <c>[ProtoModel]</c> class. Only <b>this compilation</b> is
        /// scanned, and that is complete rather than a shortcut: this exists to answer PBN0013, which
        /// can only fire for a type declared in source, and a referenced assembly cannot name a type
        /// from the assembly referencing it.
        /// </remarks>
        private sealed class OutOfBandSubTypes
        {
            // spelled out rather than nameof'd: the attribute is [Experimental], and naming the
            // symbol would make this assembly have to suppress PBN9001 to build
            private const string ProtoSubTypeAttributeName = "ProtoSubTypeAttribute";

            private readonly Dictionary<INamedTypeSymbol, HashSet<INamedTypeSymbol>> _byBase
                = new Dictionary<INamedTypeSymbol, HashSet<INamedTypeSymbol>>(SymbolEqualityComparer.Default);

            /// <remarks>
            /// Matched on the <em>original definition</em> of each side, because a declaration names
            /// a closed construction (<c>Tagged&lt;int&gt;</c>) while this diagnostic is reported
            /// against the open declaration it came from (<c>Tagged&lt;T&gt;</c>), so a plain symbol
            /// comparison never matches. Nothing is lost by the loosening: the open declaration is
            /// the only place there is to report, so "some construction of this is declared" is the
            /// most that can usefully be said. PBN0012 tolerates the same open/closed mismatch, for
            /// the same reason.
            /// </remarks>
            public bool Declares(INamedTypeSymbol baseType, INamedTypeSymbol subType)
                => _byBase.TryGetValue(baseType.OriginalDefinition, out var subTypes)
                    && subTypes.Contains(subType.OriginalDefinition);

            public static OutOfBandSubTypes Build(Compilation compilation)
            {
                var result = new OutOfBandSubTypes();
                result.Collect(compilation.Assembly.GetAttributes());
                result.Collect(compilation.SourceModule.GetAttributes());
                // a declaration on a type - a [ProtoModel] class, in practice. The walk is over the
                // types this compilation *declares*, so it is bounded by the project rather than by
                // its references, and it happens at most once per compilation
                Walk(compilation.Assembly.GlobalNamespace, result);
                return result;

                static void Walk(INamespaceOrTypeSymbol scope, OutOfBandSubTypes result)
                {
                    foreach (var member in scope.GetMembers())
                    {
                        switch (member)
                        {
                            case INamespaceSymbol ns:
                                Walk(ns, result);
                                break;
                            case INamedTypeSymbol type:
                                result.Collect(type.GetAttributes());
                                Walk(type, result);
                                break;
                        }
                    }
                }
            }

            private void Collect(ImmutableArray<AttributeData> attributes)
            {
                foreach (var attrib in attributes)
                {
                    var ac = attrib.AttributeClass;
                    if (ac is null || ac.Name != ProtoSubTypeAttributeName || !ac.InProtoBufNamespace()) continue;

                    var args = attrib.ConstructorArguments;
                    if (args.Length is not (3 or 4)) continue;
                    if (args[0].Value is not INamedTypeSymbol baseType) continue;
                    if (args[1].Value is not INamedTypeSymbol subType) continue;

                    if (!_byBase.TryGetValue(baseType.OriginalDefinition, out var subTypes))
                    {
                        _byBase.Add(baseType.OriginalDefinition,
                            subTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default));
                    }
                    subTypes.Add(subType.OriginalDefinition);
                }
            }
        }

        /// <summary>
        /// A <c>[ProtoDataFormat]</c> naming a type the resolver can never be asked about.
        /// </summary>
        /// <remarks>
        /// Both sides unwrap the <b>member</b> - a collection selects its element, and a
        /// <c>Nullable&lt;T&gt;</c> unwraps to <c>T</c> - but the declared type is compared as
        /// written. So <c>typeof(Guid?)</c> and <c>typeof(List&lt;Guid&gt;)</c> match nothing at
        /// all, silently. Gap B30 item 3; the analyzer is the right layer because the declaration
        /// is wrong wherever it sits, whether or not any contract in this compilation reaches it.
        /// </remarks>
        private static void ConsiderDataFormatDeclaration(ref SyntaxNodeAnalysisContext context)
        {
            if (context.Node is not AttributeSyntax attribute) return;
            if (context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken).Symbol
                is not IMethodSymbol { ContainingType: { } attributeType }) return;
            if (attributeType.ToDisplayString() != "ProtoBuf.ProtoDataFormatAttribute") return;
            if (attribute.ArgumentList?.Arguments.Count is not (> 0)) return;

            var first = attribute.ArgumentList.Arguments[0];
            if (first.Expression is not TypeOfExpressionSyntax typeOf) return;
            if (context.SemanticModel.GetTypeInfo(typeOf.Type, context.CancellationToken).Type is not { } declared) return;

            string? keyedOn = null, instead = null;
            if (declared is INamedTypeSymbol { IsGenericType: true } nullable
                && nullable.ConstructedFrom.SpecialType == SpecialType.System_Nullable_T)
            {
                keyedOn = "underlying type of a Nullable<T>";
                instead = nullable.TypeArguments[0].ToDisplayString();
            }
            else if (ElementOfCollection(declared) is { } element)
            {
                keyedOn = "element type of a collection";
                instead = element.ToDisplayString();
            }
            if (keyedOn is null) return;

            context.ReportDiagnostic(Diagnostic.Create(DataFormatDeclarationCannotMatch,
                typeOf.Type.GetLocation(), declared.ToDisplayString(), keyedOn, instead));
        }

        /// <summary>
        /// The element of an array or <c>IEnumerable&lt;T&gt;</c>, or null. <c>string</c> is
        /// excluded deliberately - it is a scalar here, and a perfectly reasonable thing to declare
        /// a default for even though it implements <c>IEnumerable&lt;char&gt;</c>.
        /// </summary>
        private static ITypeSymbol? ElementOfCollection(ITypeSymbol declared)
        {
            if (declared.SpecialType == SpecialType.System_String) return null;
            if (declared is IArrayTypeSymbol array) return array.ElementType;
            foreach (var iface in declared.AllInterfaces)
            {
                if (iface.ConstructedFrom?.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                {
                    return iface.TypeArguments[0];
                }
            }
            return null;
        }

        public override void Initialize(AnalysisContext ctx)
        {
            ctx.EnableConcurrentExecution();
            ctx.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
            // the disable switch is read per-callback rather than once; it is a dictionary lookup,
            // which is cheap enough to be the first thing every callback does
            //
            // the syntax-node action is registered from a compilation-start action purely so that
            // the out-of-band [ProtoSubType] links can be found once and shared - they are a
            // property of the compilation, not of any one type. Lazily, because the only thing that
            // asks for them is PBN0013, i.e. a sub-type whose base declares no include for it: most
            // compilations never build the set at all
            ctx.RegisterCompilationStartAction(start =>
            {
                var declaredSubTypes = new Lazy<OutOfBandSubTypes>(
                    () => OutOfBandSubTypes.Build(start.Compilation));

                start.RegisterSyntaxNodeAction(context =>
                {
                    if (context.Options.AnalyzerConfigOptionsProvider.BuildToolsDisabled()) return;
                    ConsiderPossibleProtoBufType(ref context, declaredSubTypes);
                }, s_syntaxKinds);
            });
            // gap B30 item 3: an ambient [ProtoDataFormat] whose declared type can never be matched.
            // Registered on the ATTRIBUTE rather than on a declaration, so it reaches every scope the
            // resolver reads - a type, a module, or an assembly - with one callback.
            ctx.RegisterSyntaxNodeAction(context =>
            {
                if (context.Options.AnalyzerConfigOptionsProvider.BuildToolsDisabled()) return;
                ConsiderDataFormatDeclaration(ref context);
            }, SyntaxKind.Attribute);
            ctx.RegisterCompilationAction(context =>
            {
                if (context.Options.AnalyzerConfigOptionsProvider.BuildToolsDisabled()) return;
                ConsiderCompilation(ref context);
            });
        }

        private void ConsiderCompilation(ref CompilationAnalysisContext context)
        {
            var pbVer = context.Compilation.GetProtobufNetVersion();
            if (pbVer is not null && pbVer.Major >= 3
                && !IsCompatibilityLevelDeclaredAtModuleOrAssembly(context.Compilation)
                && HasProtoContractsWithoutCompatibilityLevel(context.Compilation))
            {
                // so: it should be available, but not used, and there are proto-contracts that do not declare it
                context.ReportDiagnostic(Diagnostic.Create(
                        descriptor: DataContractAnalyzer.MissingCompatibilityLevel,
                        location: null,
                        messageArgs: null,
                        additionalLocations: null,
                        properties: null
                    ));
            }

            static bool HasProtoContractsWithoutCompatibilityLevel(Compilation compilation)
            {
                foreach(var typeName in compilation.Assembly.TypeNames)
                {
                    var type = compilation.Assembly.GetTypeByMetadataName(typeName);
                    if (type is not null)
                    {
                        bool hasCompatLevel = false, isProtoContract = false;
                        foreach (var attrib in type.GetAttributes())
                        {
                            var ac = attrib.AttributeClass;
                            if (ac?.Name == nameof(CompatibilityLevelAttribute) && ac.InProtoBufNamespace())
                            {
                                hasCompatLevel = true;
                                break; // we don't need more
                            }
                            if (ac?.Name == nameof(ProtoContractAttribute) && ac.InProtoBufNamespace())
                            {
                                isProtoContract = true;
                            }
                        }
                        if (isProtoContract && !hasCompatLevel) return true;
                    }
                }
                return false;
            }

            static bool IsCompatibilityLevelDeclaredAtModuleOrAssembly(Compilation compilation)
            {
                foreach (var attrib in compilation.SourceModule.GetAttributes())
                {
                    var ac = attrib.AttributeClass;
                    if (ac?.Name == nameof(CompatibilityLevelAttribute) && ac.InProtoBufNamespace())
                        return true;
                }
                foreach (var attrib in compilation.Assembly.GetAttributes())
                {
                    var ac = attrib.AttributeClass;
                    if (ac?.Name == nameof(CompatibilityLevelAttribute) && ac.InProtoBufNamespace())
                        return true;
                }
                return false;
            }
        }

        private static void ConsiderPossibleProtoBufType(ref SyntaxNodeAnalysisContext context,
            Lazy<OutOfBandSubTypes> declaredSubTypes)
        {
            if (context.ContainingSymbol is not INamedTypeSymbol type) return;
            
            switch (type?.TypeKind)
            {
                case TypeKind.Class:
                case TypeKind.Struct:
                case TypeKind.Interface:
                    ConsiderPossibleDataContractType(ref context, type, declaredSubTypes);
                    break;
                case TypeKind.Enum:
                    ConsiderEnumType(ref context, type);
                    break;
            }
        }

        private static void ConsiderEnumType(ref SyntaxNodeAnalysisContext context, INamedTypeSymbol type)
        {
            foreach (var member in type.GetMembers())
            {
                switch (member.Kind)
                {
                    case SymbolKind.Field when member is IFieldSymbol field:
                        bool ignore = false;
                        int? overrideValue = null;
                        string? overrideName = null;
                        foreach (var attrib in field.GetAttributes())
                        {
                            var ac = attrib.AttributeClass;

                            switch (ac?.Name)
                            {
                                case null: continue;
                                case nameof(ProtoIgnoreAttribute) when ac.InProtoBufNamespace():
                                    ignore = true;
                                    break;
                                case nameof(ProtoEnumAttribute) when ac.InProtoBufNamespace():
                                    if (attrib.TryGetInt32ByName(nameof(ProtoEnumAttribute.Value), out int value))
                                        overrideValue = value;
                                    if (attrib.TryGetStringByName(nameof(ProtoEnumAttribute.Name), out string s))
                                        overrideName = s;
                                    break;
                            }
                            if (ignore) break; // no point checking the rest
                        }
                        if (ignore) continue;

                        if (overrideValue is not null)
                        {
                            // - if the value is the same: it is redundant
                            // - if the value is different: it is not supported in v3
                            bool isMatch = field.ConstantValue switch
                            {
                                int i32 => i32 == overrideValue,
                                long i64 => i64 == (long)overrideValue,
                                short i16 => (int)i16 == overrideValue,
                                sbyte i8 => (int)i8 == overrideValue,
                                uint u32 => (long)u32 == (long)overrideValue,
                                ulong u64 => u64 <= int.MaxValue && (long)u64 == (long)overrideValue,
                                ushort u16 => (int)u16 == overrideValue,
                                byte u8 => (int)u8 == overrideValue,
                                char c => (int)c == overrideValue,
                                _ => false,
                            };

                            if (isMatch)
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    descriptor: DataContractAnalyzer.EnumValueRedundant,
                                    location: Utils.PickLocation(ref context, field)
                                ));
                            }
                            else
                            {
                                var v = context.Compilation.GetProtobufNetVersion();
                                context.ReportDiagnostic(Diagnostic.Create(
                                    descriptor: DataContractAnalyzer.EnumValueNotSupported,
                                    location: Utils.PickLocation(ref context, field),
                                    // this is much more of a problem if the user is targeting v3
                                    effectiveSeverity: v?.Major >= 3 ? DiagnosticSeverity.Error : DiagnosticSeverity.Info,
                                    additionalLocations: null,
                                    properties: null
                                ));

                            }
                        }

                        if (overrideName is not null && overrideName == field.Name)
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                    descriptor: DataContractAnalyzer.EnumNameRedundant,
                                    location: Utils.PickLocation(ref context, field)
                                ));
                        }
                        break;
                }
            }
        }

        private static void ConsiderPossibleDataContractType(ref SyntaxNodeAnalysisContext context,
            INamedTypeSymbol type, Lazy<OutOfBandSubTypes> declaredSubTypes)
        {
            var attribs = type.GetAttributes();

            DataContractContext? typeContext = null;
            DataContractContext Context() => typeContext ??= new DataContractContext();
            bool hasAnyConstructor = false, hasParameterlessConstructor = false;
            foreach (var attrib in type.GetAttributes())
            {
                var ac = attrib.AttributeClass;
                if (ac is null) continue;
                switch (ac.Name)
                {
                    case nameof(ProtoContractAttribute) when ac.InProtoBufNamespace():
                        Context().SetContract(type, attrib);
                        break;
                    // [DataContract] and [XmlType] are contract markers in their own right
                    // (MetaType.GetContractFamily), and the families mix - so ProtoBuf annotations on
                    // one of these are honoured, not ignored, and must not be reported as an error
                    case "DataContractAttribute" when ac.InNamespace("System", "Runtime", "Serialization"):
                    case "XmlTypeAttribute" when ac.InNamespace("System", "Xml", "Serialization"):
                        Context().SetOtherContractFamily();
                        break;
                    case nameof(ProtoIncludeAttribute) when ac.InProtoBufNamespace():
                        Context().AddInclude(type, attrib);
                        break;
                    case nameof(ProtoReservedAttribute) when ac.InProtoBufNamespace():
                        Context().AddReserved(type, attrib);
                        break;
                    case nameof(ProtoPartialMemberAttribute) when ac.InProtoBufNamespace():
                        Context().AddMember(type, attrib, null);
                        break;
                    case nameof(ProtoPartialIgnoreAttribute) when ac.InProtoBufNamespace():
                        Context().AddIgnore(type, attrib, null);
                        break;
                    case nameof(CompatibilityLevelAttribute) when ac.InProtoBufNamespace():
                        Context();
                        break;
                }
            }

            Location? ctorLocation = null;
            foreach (var member in type.GetMembers())
            {
                switch (member)
                {
                    case IPropertySymbol:
                    case IFieldSymbol:
                        var memberAttribs = member.GetAttributes();
                        foreach (var attrib in memberAttribs)
                        {
                            var ac = attrib.AttributeClass;
                            if (ac is null) continue;

                            switch (ac.Name)
                            {
                                case nameof(ProtoMemberAttribute) when ac.InProtoBufNamespace():
                                    Context().AddMember(member, attrib, member.Name);
                                    break;
                                case nameof(ProtoIgnoreAttribute) when ac.InProtoBufNamespace():
                                    Context().AddIgnore(member, attrib, member.Name);
                                    break;
                                case nameof(ProtoMapAttribute) when ac.InProtoBufNamespace():
                                    Context();
                                    break;
                                case nameof(CompatibilityLevelAttribute) when ac.InProtoBufNamespace():
                                    Context();
                                    break;
                            }
                        }
                        break;
                    case IMethodSymbol method when method.MethodKind == MethodKind.Constructor:
                        hasAnyConstructor = true;
                        if (method.Parameters.Any())
                        {
                            if (ctorLocation is null && method.Locations.Length != 0)
                            {
                                ctorLocation = method.Locations[0];
                            }
                        }
                        else
                        {
                            hasParameterlessConstructor = true;
                        }
                        break;
                }
            }
            if (typeContext is not null)
            {
                // an interface contract works - it is an inheritance root like any other - but the
                // layering is a trap: the interface's own declared members are written *in addition
                // to* the implementation's, so a property declared on both goes on the wire twice
                if (type.TypeKind == TypeKind.Interface
                    && typeContext.HasFlag(DataContractContextFlags.IsProtoContract))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        descriptor: DataContractAnalyzer.ProtoContractOnInterface,
                        location: Utils.PickLocation(ref context, type),
                        messageArgs: new object[] { type.Name },
                        additionalLocations: null,
                        properties: null
                    ));
                }

                if (!type.IsAbstract // the library won't be directly creating it, so: N/A
                    && hasAnyConstructor && !hasParameterlessConstructor
                    && typeContext.HasFlag(DataContractContextFlags.IsProtoContract)
                    && !typeContext.HasFlag(DataContractContextFlags.SkipConstructor)
                    // with a surrogate the library constructs *that* and converts, so the type
                    // itself never needs a constructor - which is the point of surrogating an
                    // immutable type in the first place
                    && !typeContext.HasFlag(DataContractContextFlags.HasSurrogate)
                )
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        descriptor: DataContractAnalyzer.ConstructorMissing,
                        location: ctorLocation ?? Utils.PickLocation(ref context, type),
                        messageArgs: null,
                        additionalLocations: null,
                        properties: null
                    ));
                }
                typeContext.ReportProblems(context, type);
            }

            if (type.BaseType is not null)
            {
                bool baseIsContract = false, currentTypeIsDeclared = false, baseSkipsUnknownSubtypes = false;
                foreach (var attrib in type.BaseType.GetAttributes())
                {
                    var ac = attrib.AttributeClass;
                    if (ac is null) continue;
                    switch (ac.Name)
                    {
                        case nameof(ProtoContractAttribute) when ac.InProtoBufNamespace():
                            if (attrib.TryGetBooleanByName(nameof(ProtoContractAttribute.IgnoreUnknownSubTypes), out var b))
                                baseSkipsUnknownSubtypes = b;
                            baseIsContract = true;
                            break;
                        case nameof(ProtoIncludeAttribute) when ac.InProtoBufNamespace():
                            if (attrib.TryGetTypeByName(nameof(ProtoIncludeAttribute.KnownType), out var knownType) &&
                                SymbolEqualityComparer.Default.Equals(knownType, type))
                            {
                                currentTypeIsDeclared = true;
                            }
                            break;
                    }
                }
                if (baseIsContract && !baseSkipsUnknownSubtypes)
                {
                    if (typeContext is null || !typeContext.HasFlag(DataContractContextFlags.IsProtoContract))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            descriptor: DataContractAnalyzer.SubTypeShouldBeProtoContract,
                            location: Utils.PickLocation(ref context, type),
                            messageArgs: new object[] { type.BaseType.ToDisplayString(), type.ToDisplayString() },
                            additionalLocations: null,
                            properties: null
                        ));
                    }
                    if (!currentTypeIsDeclared && declaredSubTypes.Value.Declares(type.BaseType, type))
                    {
                        // the linkage exists, it is just not on the base type - which is the whole
                        // point of [ProtoSubType]: the base may be in a package that has never heard
                        // of this type. Telling someone to write a [ProtoInclude] they cannot write
                        // is noise, so this counts as declared
                        currentTypeIsDeclared = true;
                    }
                    if (!currentTypeIsDeclared)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            descriptor: DataContractAnalyzer.IncludeNotDeclared,
                            location: Utils.PickLocation(ref context, type),
                            messageArgs: new object[] { type.BaseType.ToDisplayString(), type.ToDisplayString() },
                            additionalLocations: null,
                            properties: null
                        ));
                    }

                }
            }
        }
    }
}
