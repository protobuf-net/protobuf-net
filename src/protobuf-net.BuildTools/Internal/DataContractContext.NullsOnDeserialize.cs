#nullable enable
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using ProtoBuf.BuildTools.Analyzers;
using ProtoBuf.Internal;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace ProtoBuf.BuildTools.Internal
{
    partial class DataContractContext
    {
        // What deserialization leaves in a member that the payload does not carry: whatever
        // construction left there, since nothing is written for an empty collection or a null value.
        // Three rules turn on that one question; docs/rules has each in full, and every runtime
        // behaviour relied on here was probed against RuntimeTypeModel.
        //
        // - PBN0028: a non-nullable collection left null - by SkipConstructor, by a struct contract,
        //   or by nothing assigning it in the constructor protobuf-net calls;
        // - PBN0030: any other non-nullable member left null. A non-null string or message is
        //   written even when empty, so this is only reported where no initializer can run at all;
        // - PBN0029: a nullable member whose initializer turns a null into a value.
        internal void ReportNullsOnDeserialize(SyntaxNodeAnalysisContext context, INamedTypeSymbol type)
        {
            // with a surrogate protobuf-net constructs the surrogate and converts, and with a
            // hand-written serializer that serializer does the constructing - never us, either way
            if (!HasFlag(DataContractContextFlags.IsProtoContract)
                || HasFlag(DataContractContextFlags.HasSurrogate)
                || HasFlag(DataContractContextFlags.HasSerializer)
                || type.TypeKind == TypeKind.Interface) return;

            // a type protobuf-net treats as a collection is serialized as that collection, and its
            // members are never read
            if (IsRepeated(type)) return;

            // SkipConstructor belongs to the concrete type being read, never to its bases: it is inert on
            // an abstract type, and a sub-type that sets it strips the members it inherits from here
            bool skipsItself = HasFlag(DataContractContextFlags.SkipConstructor) && !type.IsAbstract;
            var (skippingSubTypes, constructedSubTypes) = WalkSubTypes(type);

            // whether an initializer runs on some path: this type constructed as usual, a sub-type
            // that is, or an abstract type whose sub-types cannot all be seen
            bool initializerRuns = !type.IsValueType
                && (constructedSubTypes.Count != 0 || (type.IsAbstract ? skippingSubTypes.Count == 0 : !skipsItself));

            // worked out at most once, and only for a type with a member that needs them
            HashSet<string>? restored = null, resetBeforeRead = null;
            List<(INamedTypeSymbol Type, HashSet<string> Assigned)>? skippingAs = null, constructedAs = null;

            foreach (var candidate in type.GetMembers())
            {
                if (candidate.IsStatic || candidate is not IFieldSymbol storage)
                {
                    continue; // const included
                }

                ISymbol member;
                ITypeSymbol memberType;
                NullableAnnotation annotation;
                switch (storage)
                {
                    // an auto-property's storage is its backing field, which is how a getter-only
                    // one and a positional record parameter are caught; reported as the property,
                    // since that is what the reader wrote
                    case { IsImplicitlyDeclared: true, AssociatedSymbol: IPropertySymbol property }:
                        (member, memberType, annotation) = (property, property.Type, property.NullableAnnotation);
                        break;
                    case { IsImplicitlyDeclared: false }:
                        (member, memberType, annotation) = (storage, storage.Type, storage.NullableAnnotation);
                        break;
                    default:
                        continue;
                }

                // an oblivious reference has promised nothing either way, and a plain value type
                // cannot be null
                bool nullable = IsNullable(memberType, annotation);
                if (!nullable && (!memberType.IsReferenceType || annotation != NullableAnnotation.NotAnnotated)) continue;

                // a partial type is visited once per declaration; the part declaring the member owns
                // it - tested before anything that walks interfaces or attributes, since every other
                // part of the type throws the member away here
                if (member.Locations.IsEmpty
                    || member.Locations[0] is not { SourceTree: not null } location
                    || location.SourceTree != context.Node.SyntaxTree
                    || !context.Node.FullSpan.Contains(location.SourceSpan))
                {
                    continue;
                }

                if (nullable)
                {
                    ReportIfInitializerLosesNull(member, memberType, location);
                    continue;
                }

                // `get => field ??= [];` (C# 14) never hands out the null its storage holds
                if (HasGetterBody(member, context.CancellationToken))
                {
                    continue;
                }

                if (IsRepeated(memberType)) ReportIfCollectionLeftNull(member, storage, location);
                else ReportIfLeftNull(member, storage, location);
            }

            bool IsRestored(ISymbol member)
                => (restored ??= AssignedInDeserializationCallbacks(type, IsProtoSubType(type), beforeReadOnly: false, context.CancellationToken)).Contains(member.Name);

            // why the member is read into an instance that was never constructed, or null where it never
            // is - or only as a sub-type that makes up for it, by overriding the root's callback
            string? WhyNotConstructed(ISymbol member)
            {
                if (type.IsValueType) return "a struct contract is never constructed on deserialize, so no constructor or initializer runs";
                if (skipsItself) return "SkipConstructor means no constructor or initializer runs on deserialize";
                skippingAs ??= GetReadAs(type, skippingSubTypes, constructed: false, context.SemanticModel, context.CancellationToken);
                foreach (var (subType, assigned) in skippingAs)
                {
                    if (!assigned.Contains(member.Name)) return $"SkipConstructor on the sub-type '{subType.Name}' means no constructor or initializer runs when one is deserialized";
                }
                return null;
            }

            // why construction leaves the member null, or null where it does not. A member that is never
            // written is whatever the constructor left, deserialized or not - the compiler's business
            string? WhyConstructedNull(ISymbol member, IFieldSymbol storage)
            {
                if (!IsWritten(member, storage) || HasNonNullInitializer(member, context.SemanticModel, context.CancellationToken)) return null;
                constructedAs ??= GetReadAs(type, constructedSubTypes, constructed: true, context.SemanticModel, context.CancellationToken);
                foreach (var (concrete, assigned) in constructedAs)
                {
                    if (!assigned.Contains(member.Name))
                    {
                        return "nothing assigns it when protobuf-net constructs the " + (type.IsAbstract ? $"sub-type '{concrete.Name}'" : "instance");
                    }
                }
                return null;
            }

            // PBN0029
            void ReportIfInitializerLosesNull(ISymbol member, ITypeSymbol memberType, Location location)
            {
                // only where the initializer runs, on a member that is written, and where nothing else
                // tracks presence: {Name}Specified does, being assigned on read, but ShouldSerialize{Name}
                // only decides the write. A collection that is not null-wrapped writes null and empty
                // alike - as nothing - so one comes back as the other with or without the initializer
                if (!initializerRuns || !HasProtoBufAttribute(member, nameof(ProtoMemberAttribute))
                    || (IsRepeated(memberType) && !HasProtoBufAttribute(member, nameof(NullWrappedCollectionAttribute)))
                    || !HasNonNullInitializer(member, context.SemanticModel, context.CancellationToken)
                    || HasSpecifiedProperty(type, member.Name)) return;

                // only a callback that runs before the fields are read can put the null back
                resetBeforeRead ??= AssignedInDeserializationCallbacks(type, IsProtoSubType(type), beforeReadOnly: true, context.CancellationToken);
                if (resetBeforeRead.Contains(member.Name)) return;

                bool declaredDefault = HasDeclaredDefault(member);
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NullableMemberInitialized,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        memberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableValue
                            && HasProtoBufAttribute(member, nameof(NullWrappedValueAttribute)) && WrapsZeroAsEmpty(nullableValue.TypeArguments[0])
                            ? ", as does a zero or false, which [NullWrappedValue] writes as an empty wrapper"
                            : "",
                        DescribeNullableFixes(declaredDefault, IsAssignableAfterConstruction(member)),
                    },
                    additionalLocations: null,
                    properties: declaredDefault
                        ? DiagnosticPropertiesBuilder.Create().Add(NullableMemberDeclaredDefaultKey, "true").Build()
                        : null
                ));
            }

            // PBN0030
            void ReportIfLeftNull(ISymbol member, IFieldSymbol storage, Location location)
            {
                if (WhyNotConstructed(member) is not { } notConstructed || IsRestored(member)) return;

                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NonNullableMemberLeftNull,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        notConstructed,
                        IsWritten(member, storage) ? "it is null whenever the payload does not carry it" : "it is not serialized, so it is null after every deserialize",
                        DescribeFixes(constructed: false, hasProtoMember: false, IsAssignableAfterConstruction(member)),
                    },
                    additionalLocations: null,
                    // the same code fix serves it, and "not constructed" rules out initializing it
                    properties: DiagnosticPropertiesBuilder.Create()
                        .Add(CollectionLeftNullConstructedKey, "false")
                        .Build()
                ));
            }

            // PBN0028
            void ReportIfCollectionLeftNull(ISymbol member, IFieldSymbol storage, Location location)
            {
                if (HasProtoBufAttribute(member, nameof(NullWrappedCollectionAttribute))) return;

                var notConstructed = WhyNotConstructed(member);
                if ((notConstructed ?? WhyConstructedNull(member, storage)) is not { } reason || IsRestored(member)) return;

                // [NullWrappedCollection] is only offered where [ProtoMember] says the member is written:
                // conservative, since ImplicitFields and [DataMember] write it too
                bool hasProtoMember = HasProtoBufAttribute(member, nameof(ProtoMemberAttribute));
                bool constructed = notConstructed is null;
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NonNullableCollectionLeftNull,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        reason,
                        DescribeFixes(constructed, hasProtoMember, IsAssignableAfterConstruction(member)),
                    },
                    additionalLocations: null,
                    properties: DiagnosticPropertiesBuilder.Create()
                        .Add(CollectionLeftNullConstructedKey, constructed ? "true" : "false")
                        .Add(CollectionLeftNullHasProtoMemberKey, hasProtoMember ? "true" : "false")
                        .Build()
                ));
            }
        }

        // whether protobuf-net writes the member, as MetaType decides it: named by [ProtoMember] or
        // [ProtoPartialMember]; by ImplicitFields, under which no other family counts; or, on a
        // [DataContract], by a [DataMember] that declares its Order, or need not with InferTagFromName.
        // AllFields goes by the field, so for an auto-property by its storage, which the attributes on
        // the property say nothing about
        private bool IsWritten(ISymbol member, IFieldSymbol storage)
        {
            if (_members is not null && _members.Any(written => written.MemberName == member.Name || written.MemberName == storage.Name))
            {
                return true;
            }

            ISymbol serialized = _implicitFields == ImplicitFields.AllFields ? storage : member;

            if (ShouldIgnore(serialized.Name))
            {
                return false;
            }

            return _implicitFields switch
            {
                ImplicitFields.None => HasFlag(DataContractContextFlags.IsDataContract) && !HasFlag(DataContractContextFlags.UseProtoMembersOnly)
                    && serialized.GetAttributes().Any(attrib => attrib.AttributeClass is { Name: "DataMemberAttribute" } ac
                        && ac.InNamespace("System", "Runtime", "Serialization")
                        && (HasFlag(DataContractContextFlags.InferTagFromName) || (attrib.TryGetInt32ByName("Order", out var order) && order > 0))),
                // a property goes by its getter, whatever the setter is
                ImplicitFields.AllPublic => !IsNonSerialized(serialized)
                    && (member is IPropertySymbol property ? property.GetMethod : member) is { DeclaredAccessibility: Accessibility.Public },
                _ => !IsNonSerialized(serialized),
            };

            static bool IsNonSerialized(ISymbol symbol) =>
                symbol
                    .GetAttributes()
                    .Any(attrib =>
                        attrib.AttributeClass is { Name: nameof(NonSerializedAttribute) } ac
                        && ac.InNamespace(nameof(System)));
        }

        // which remedies apply, for the message and for the code fix: an initializer only helps when
        // a constructor runs, null-wrapping only when the member is written, and a callback is the
        // one thing that works when nothing is constructed - provided the callback may assign it
        internal const string CollectionLeftNullConstructedKey = "Constructed";
        internal const string CollectionLeftNullHasProtoMemberKey = "HasProtoMember";

        private static string DescribeFixes(bool constructed, bool hasProtoMember, bool assignable)
        {
            var fixes = new List<string> { "declare it nullable" };
            if (constructed) fixes.Add("initialize it");
            if (hasProtoMember) fixes.Add("mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format)");
            if (!constructed && assignable) fixes.Add("restore it in a deserialization callback");
            return fixes.Count == 1 ? fixes[0]
                : string.Join(", ", fixes.Take(fixes.Count - 1)) + ", or " + fixes[fixes.Count - 1];
        }

        // whether an ordinary method - which a callback is - may assign the member: not a readonly
        // field (CS0191), a getter-only property (CS0200), nor an init-only one (CS8852), which is
        // what a positional record's parameter becomes
        private static bool IsAssignableAfterConstruction(ISymbol member) => member switch
        {
            IFieldSymbol field => !field.IsReadOnly,
            IPropertySymbol property => property.SetMethod is { IsInitOnly: false },
            _ => false,
        };

        // PBN0029's remedies. A declared default stops its own value being written, so it has to go
        // too: without the initializer, or reset to null, the receiver would get null for it instead
        internal const string NullableMemberDeclaredDefaultKey = "DeclaredDefault";

        private static string DescribeNullableFixes(bool declaredDefault, bool assignable)
        {
            var remove = declaredDefault ? "remove the initializer and the [DefaultValue]" : "remove the initializer";
            if (!assignable) return remove;
            return remove + ", or " + (declaredDefault ? "remove the [DefaultValue] and " : "")
                + "reset it to null in a [ProtoBeforeDeserialization] callback";
        }

        // a [DefaultValue] that declares anything: null means "no declared default" (see
        // HasEffectiveDeclaredDefault), but on a nullable member even a zero is a value that is then
        // not written, so that is all that is ruled out here
        private static bool HasDeclaredDefault(ISymbol member)
        {
            foreach (var attrib in member.GetAttributes())
            {
                if (attrib.AttributeClass is not { Name: nameof(DefaultValueAttribute) } ac
                    || !ac.InNamespace(nameof(System), nameof(System.ComponentModel))) continue;
                var args = attrib.ConstructorArguments;
                return args.Length switch
                {
                    1 => !args[0].IsNull,
                    2 => !args[1].IsNull,
                    _ => false,
                };
            }
            return false;
        }

        // The concrete types below this one, through [ProtoInclude] at any depth: those whose own
        // SkipConstructor means they are read without being constructed, and those constructed as usual.
        // Only [ProtoInclude] is visible here: a sub-type linked by [ProtoSubType], or added at run time
        // with AddSubType, is missed.
        private static (List<INamedTypeSymbol> Skipping, List<INamedTypeSymbol> Constructed) WalkSubTypes(INamedTypeSymbol type)
        {
            List<INamedTypeSymbol> skipping = [], constructed = [];
            var seen = new HashSet<ISymbol>([type], SymbolEqualityComparer.Default);
            var pending = new Stack<INamedTypeSymbol>([type]);
            while (pending.Count != 0)
            {
                foreach (var attrib in pending.Pop().GetAttributes())
                {
                    if (attrib.AttributeClass is not { Name: nameof(ProtoIncludeAttribute) } ac
                        || !ac.InProtoBufNamespace()
                        || !attrib.TryGetTypeByName(nameof(ProtoIncludeAttribute.KnownType), out var known)
                        || known is not INamedTypeSymbol subType || !seen.Add(subType))
                    {
                        continue;
                    }

                    if (!subType.IsAbstract)
                    {
                        var skips = GetProtoContract(subType) is { } contract
                                    && contract.TryGetBooleanByName(nameof(ProtoContractAttribute.SkipConstructor), out var skip) && skip;

                        (skips ? skipping : constructed).Add(subType);
                    }

                    pending.Push(subType);
                }
            }

            return (skipping, constructed);
        }

        // The concrete types the type is read as, each with the names that are assigned when it is: the
        // given sub-types, or just the type itself where it is concrete and constructed - as a base that
        // can be read as itself, it answers for itself whatever its sub-types do. Empty when one of them
        // cannot be answered for, which stands the whole check down, and so for an abstract type with no
        // concrete sub-type in sight: what that is read as is not known here.
        private static List<(INamedTypeSymbol Type, HashSet<string> Assigned)> GetReadAs(INamedTypeSymbol type, List<INamedTypeSymbol> subTypes, bool constructed, SemanticModel model, CancellationToken cancellationToken)
        {
            var readAs = new List<(INamedTypeSymbol Type, HashSet<string> Assigned)>();
            var assigned = new HashSet<string>(StringComparer.Ordinal);
            if (constructed)
            {
                if (!TryCollectAssignedByConstructor(type, anyConstructor: type.IsAbstract, assigned, cancellationToken)) return readAs;
                if (!type.IsAbstract)
                {
                    readAs.Add((type, assigned));
                    return readAs;
                }
            }

            foreach (var subType in subTypes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var names = new HashSet<string>(assigned, StringComparer.Ordinal);
                // the sub-type itself, then whatever lies between it and the type
                for (INamedTypeSymbol? level = subType;
                    level is not null && !SymbolEqualityComparer.Default.Equals(level.OriginalDefinition, type.OriginalDefinition);
                    level = level.BaseType)
                {
                    names.UnionWith(AssignedInDeserializationCallbacks(level, isSubType: true, beforeReadOnly: false, cancellationToken));

                    // an override is what the member then reads: its own storage, or whatever its getter makes of it
                    foreach (var property in level.GetMembers().OfType<IPropertySymbol>())
                    {
                        if (property.IsOverride
                            && (HasGetterBody(property, cancellationToken) || (constructed && HasNonNullInitializer(property, model, cancellationToken))))
                        {
                            names.Add(property.Name);
                        }
                    }

                    if (constructed && !TryCollectAssignedByConstructor(level, anyConstructor: !ReferenceEquals(level, subType), names, cancellationToken))
                    {
                        readAs.Clear();
                        return readAs;
                    }
                }
                readAs.Add((subType, names));
            }
            return readAs;
        }

        // The names assigned by whichever of one type's constructors can run: the parameterless one,
        // or - where a sub-type picks, with anyConstructor - any of them. False when that cannot be
        // answered: no constructor to call is PBN0015's error rather than ours, and a `: this(...)`
        // chain could assign anything (a positional record's parameterless constructor must have one).
        private static bool TryCollectAssignedByConstructor(INamedTypeSymbol type, bool anyConstructor, HashSet<string> assigned, CancellationToken cancellationToken)
        {
            bool any = false;
            foreach (var ctor in type.InstanceConstructors)
            {
                if (ctor.Parameters.Length != 0 && !anyConstructor) continue;
                any = true;
                foreach (var reference in ctor.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax(cancellationToken) is not ConstructorDeclarationSyntax declaration)
                    {
                        // a primary constructor, declared by the type itself: a positional record's
                        // assigns its members from its parameters, which only a sub-type reaches
                        if (ctor.Parameters.Length != 0) return false;
                        continue;
                    }
                    if (declaration.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) == true) return false;
                    CollectAssigned(declaration, type, assigned);
                }
            }
            return any;
        }

        // whether a property's getter is the author's own code rather than the compiler's
        private static bool HasGetterBody(ISymbol member, CancellationToken cancellationToken)
            => member is IPropertySymbol { GetMethod: { } getter } && getter.DeclaringSyntaxReferences.Any(reference
                => reference.GetSyntax(cancellationToken) is ArrowExpressionClauseSyntax
                    or AccessorDeclarationSyntax { Body: not null } or AccessorDeclarationSyntax { ExpressionBody: not null });

        // an initializer runs as part of every constructor, so anything but a spelled-out null counts
        private static bool HasNonNullInitializer(ISymbol member, SemanticModel model, CancellationToken cancellationToken)
        {
            foreach (var reference in member.DeclaringSyntaxReferences)
            {
                var value = reference.GetSyntax(cancellationToken) switch
                {
                    PropertyDeclarationSyntax property => property.Initializer?.Value,
                    VariableDeclaratorSyntax variable => variable.Initializer?.Value,
                    _ => null,
                };
                if (value is not null && !IsSpelledOutNull(value, model, cancellationToken)) return true;
            }
            return false;
        }

        // `null`, `default` or `default(T)`, with or without `!` or a cast: how CS8618 is routinely
        // silenced on a DTO, and it assigns nothing. Asked of the semantic model rather than read off
        // the syntax, since on a Nullable<T> `default(int)` is a zero and `(int?)null` is a null.
        // Shared with the code fix, which removes exactly what this treats as no initializer - were
        // the two to drift, it would leave one behind or take a real one away
        internal static bool IsSpelledOutNull(ExpressionSyntax value, SemanticModel model, CancellationToken cancellationToken)
        {
            while (true)
            {
                switch (value)
                {
                    case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                        value = postfix.Operand;
                        continue;
                    case ParenthesizedExpressionSyntax parenthesized:
                        value = parenthesized.Expression;
                        continue;
                }
                break;
            }

            // in another file, which this model cannot answer for. Only the initializer of an override is
            // asked about from there, and that is of a reference type, so the spelling settles it
            if (value.SyntaxTree != model.SyntaxTree)
            {
                return value.Kind() is SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression or SyntaxKind.DefaultExpression;
            }

            return model.GetOperation(value, cancellationToken) is { } operation && IsNull(operation);

            // a conversion to a non-nullable value type yields a value whatever it converts, and a
            // default is null exactly when its type can be
            static bool IsNull(IOperation operation) => operation switch
            {
                IConversionOperation conversion => CanBeNull(conversion.Type) && IsNull(conversion.Operand),
                IDefaultValueOperation @default => CanBeNull(@default.Type),
                _ => operation.ConstantValue is { HasValue: true, Value: null },
            };

            static bool CanBeNull(ITypeSymbol? type) => type is null || type.IsReferenceType
                || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                || type is ITypeParameterSymbol { IsValueType: false };
        }

        // What protobuf-net writes as a repeated field: an array or an IEnumerable<T>, bytes and
        // strings aside. IsRepeatedLike also takes the non-generic IEnumerable, which the runtime
        // treats as an ordinary message (probed), and so is an IgnoreListHandling type - and an
        // empty message *is* written. [NullWrappedCollection] is what makes an empty one written too
        private static bool IsRepeated(ITypeSymbol type)
            => IsRepeatedLike(type)
                && (type is IArrayTypeSymbol || IsEnumerableOfT(type) || type.AllInterfaces.Any(IsEnumerableOfT))
                && !(GetProtoContract(type) is { } contract
                    && contract.TryGetBooleanByName(nameof(ProtoContractAttribute.IgnoreListHandling), out var ignore) && ignore);

        private static bool IsEnumerableOfT(ITypeSymbol type)
            => type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T;

        private static AttributeData? GetProtoContract(ITypeSymbol type)
            => type.GetAttributes().FirstOrDefault(attrib => attrib.AttributeClass is { Name: nameof(ProtoContractAttribute) } ac
                && ac.InProtoBufNamespace());

        private static bool HasProtoBufAttribute(ISymbol member, string name)
            => member.GetAttributes().Any(attrib => attrib.AttributeClass is { } ac && ac.Name == name && ac.InProtoBufNamespace());

        // inside a [NullWrappedValue] wrapper the value is an ordinary field at 1, so a zero or false
        // is left out and the wrapper goes out empty - and an empty wrapper, read into an existing
        // value, leaves it alone (probed for bool, char, byte, short, int, uint, long, ulong, nint,
        // float and double). Not so for an enum, whose zero is written explicitly, nor a string,
        // which is written even empty
        private static bool WrapsZeroAsEmpty(ITypeSymbol valueType) => valueType.SpecialType switch
        {
            SpecialType.System_Boolean or SpecialType.System_Char
            or SpecialType.System_SByte or SpecialType.System_Byte
            or SpecialType.System_Int16 or SpecialType.System_UInt16
            or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64
            or SpecialType.System_IntPtr or SpecialType.System_UIntPtr
            or SpecialType.System_Single or SpecialType.System_Double => true,
            _ => false,
        };

        // The names a deserialization callback assigns: the one thing that restores a member however
        // the instance was made, since it runs on the new instance before or after the fields are
        // read - or, with beforeReadOnly, only before, which is the one point where resetting a
        // member to null still lets the payload decide. Only the hierarchy root's callbacks run -
        // TypeSerializer checks IsRootType - so on a sub-type a method counts only by overriding one
        // the root declares, and its own attribute does nothing (probed). Matched by name, as
        // IsAssignedInInstanceConstructor is, since this only ever suppresses a warning; `Items ??=
        // new();` in an after-hook is the idiomatic form.
        private static HashSet<string> AssignedInDeserializationCallbacks(INamedTypeSymbol type, bool isSubType, bool beforeReadOnly, CancellationToken cancellationToken)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
            {
                if (!(isSubType ? OverridesDeserializationCallback(method, beforeReadOnly) : IsDeserializationCallback(method, beforeReadOnly))) continue;
                foreach (var reference in method.DeclaringSyntaxReferences)
                {
                    CollectAssigned(reference.GetSyntax(cancellationToken), type, names);
                }
            }
            return names;
        }

        // below another contract in a hierarchy: a base class or interface whose [ProtoInclude] names
        // this type. A contract base that does *not* include it leaves this type a root of its own,
        // whose callbacks do run (probed) - PBN0013 is what reports that shape
        private static bool IsProtoSubType(INamedTypeSymbol type)
        {
            if (type.BaseType is { } baseType && Includes(baseType)) return true;
            foreach (var iface in type.AllInterfaces)
            {
                if (Includes(iface)) return true;
            }
            return false;

            bool Includes(INamedTypeSymbol candidate)
            {
                foreach (var attrib in candidate.GetAttributes())
                {
                    if (attrib.AttributeClass is { Name: nameof(ProtoIncludeAttribute) } ac && ac.InProtoBufNamespace()
                        && attrib.TryGetTypeByName(nameof(ProtoIncludeAttribute.KnownType), out var known)
                        && SymbolEqualityComparer.Default.Equals(known.OriginalDefinition, type.OriginalDefinition))
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        // the root's, that is: one first declared further down is never called, overridden or not (probed)
        private static bool OverridesDeserializationCallback(IMethodSymbol method, bool beforeReadOnly)
        {
            for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
            {
                if (IsDeserializationCallback(overridden, beforeReadOnly) && !IsProtoSubType(overridden.ContainingType)) return true;
            }
            return false;
        }

        // both callback families MetaType honours, at the two points that run on the receiving end
        private static bool IsDeserializationCallback(IMethodSymbol method, bool beforeReadOnly)
        {
            foreach (var attrib in method.GetAttributes())
            {
                var ac = attrib.AttributeClass;
                if (ac is null) continue;
                switch (ac.Name)
                {
                    case nameof(ProtoBeforeDeserializationAttribute) when ac.InProtoBufNamespace():
                    case "OnDeserializingAttribute" when ac.InNamespace("System", "Runtime", "Serialization"):
                        return true;
                    case nameof(ProtoAfterDeserializationAttribute) when !beforeReadOnly && ac.InProtoBufNamespace():
                    case "OnDeserializedAttribute" when !beforeReadOnly && ac.InNamespace("System", "Runtime", "Serialization"):
                        return true;
                }
            }
            return false;
        }

        // What a constructor or callback body assigns, by name: `x = ...`, `this.x = ...` and
        // `base.x = ...` (so `??=` too), each element of a tuple deconstruction, an `out` or `ref`
        // argument, and whatever [MemberNotNull] promises for a helper it calls or a property setter it
        // assigns through - which is how nullable-aware code initializes from a helper, and the compiler
        // accepts it as initialized.
        private static void CollectAssigned(SyntaxNode body, INamedTypeSymbol type, HashSet<string> names)
        {
            foreach (var node in body.DescendantNodes())
            {
                switch (node)
                {
                    case AssignmentExpressionSyntax assignment:
                        AddTarget(assignment.Left);
                        break;
                    case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword):
                        AddTarget(argument.Expression);
                        break;
                    case InvocationExpressionSyntax invocation when TargetName(invocation.Expression) is { } called:
                        foreach (var method in MembersNamed(called).OfType<IMethodSymbol>()) AddMemberNotNull(method);
                        break;
                }
            }

            void AddTarget(ExpressionSyntax target)
            {
                if (target is TupleExpressionSyntax tuple)
                {
                    foreach (var argument in tuple.Arguments) AddTarget(argument.Expression);
                }
                else if (TargetName(target) is { } name && names.Add(name))
                {
                    foreach (var property in MembersNamed(name).OfType<IPropertySymbol>()) AddMemberNotNull(property.SetMethod);
                }
            }

            // inherited ones too: a sub-type's constructor may go through a helper its base declares
            IEnumerable<ISymbol> MembersNamed(string name)
            {
                for (INamedTypeSymbol? level = type; level is not null; level = level.BaseType)
                {
                    foreach (var member in level.GetMembers(name)) yield return member;
                }
            }

            void AddMemberNotNull(IMethodSymbol? method)
            {
                if (method is null) return;
                foreach (var attrib in method.GetAttributes())
                {
                    if (attrib.AttributeClass is not { Name: "MemberNotNullAttribute" } ac
                        || !ac.InNamespace("System", "Diagnostics", "CodeAnalysis")
                        || attrib.ConstructorArguments.Length != 1) continue;
                    var arg = attrib.ConstructorArguments[0];
                    if (arg.Kind == TypedConstantKind.Array)
                    {
                        foreach (var value in arg.Values)
                        {
                            if (value.Value is string member) names.Add(member);
                        }
                    }
                    else if (arg.Value is string member)
                    {
                        names.Add(member);
                    }
                }
            }
        }
    }
}
