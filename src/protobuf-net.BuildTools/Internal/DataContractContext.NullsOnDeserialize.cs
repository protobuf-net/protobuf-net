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
        // - PBN0029: a nullable member whose initializer turns a null into a value - or, with that put
        //   right by a callback, whose declared default is what turns into null.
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
            var (skippingSubTypes, constructedSubTypes) = WalkSubTypes(type, context.CancellationToken);

            // whether an initializer runs on some path: this type constructed as usual, a sub-type
            // that is, or an abstract type whose sub-types cannot all be seen
            bool initializerRuns = !type.IsValueType
                && (constructedSubTypes.Count != 0 || (type.IsAbstract ? skippingSubTypes.Count == 0 : !skipsItself));

            // worked out at most once, and only for a type with a member that needs them
            (HashSet<string>? Own, HashSet<string>? Inherited) restored = default, constructed = default, reset = default;
            HashSet<string>? nulled = null;
            List<(INamedTypeSymbol Type, HashSet<string> Assigned)>? restoredBelow = null, constructedBelow = null, resetBelow = null;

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

            // whether the type itself assigns the member - or, for an override, a level above, which does
            // so through the virtual property. A member of the same name up there is otherwise another one
            bool IsAssignedHere(ISymbol member, ref (HashSet<string>? Own, HashSet<string>? Inherited) assigned, bool construct, bool beforeReadOnly = false)
                => (member.IsOverride
                    ? assigned.Inherited ??= AssignedBetween(type, null, construct, beforeReadOnly, context.CancellationToken)
                    : assigned.Own ??= AssignedBetween(type, type.BaseType, construct, beforeReadOnly, context.CancellationToken)).Contains(member.Name);

            // what each of the sub-types, and the levels between it and the type, assigns on top of that
            List<(INamedTypeSymbol Type, HashSet<string> Assigned)> AssignedBelow(List<INamedTypeSymbol> subTypes, bool construct, bool beforeReadOnly = false)
                => subTypes.ConvertAll(subType => (subType, AssignedBetween(subType, type, construct, beforeReadOnly, context.CancellationToken)));

            static INamedTypeSymbol? FirstWithout(ISymbol member, List<(INamedTypeSymbol Type, HashSet<string> Assigned)> below)
                => below.FirstOrDefault(subType => !subType.Assigned.Contains(member.Name)).Type;

            // why the member is left null in an instance that was never constructed, or null where it is not
            string? WhyNotConstructed(ISymbol member)
            {
                string reason;
                if (type.IsValueType) reason = "a struct contract is never constructed on deserialize, so no constructor or initializer runs";
                else if (skipsItself) reason = "SkipConstructor means no constructor or initializer runs on deserialize";
                else if (FirstWithout(member, restoredBelow ??= AssignedBelow(skippingSubTypes, construct: false)) is { } subType)
                {
                    reason = $"SkipConstructor on the sub-type '{subType.Name}' means no constructor or initializer runs when one is deserialized";
                }
                else return null;

                return IsAssignedHere(member, ref restored, construct: false) ? null : reason;
            }

            // why construction leaves the member null, or null where it does not. A member that is never
            // written is whatever the constructor left, deserialized or not - the compiler's business
            string? WhyConstructedNull(ISymbol member, IFieldSymbol storage)
            {
                if (!IsWritten(member, storage)) return null;

                if (IsNulledByConstructor(member))
                {
                    return IsAssignedHere(member, ref restored, construct: false) ? null : "the constructor that protobuf-net calls sets it to null";
                }

                if (HasNonNullInitializer(member, context.SemanticModel, context.CancellationToken)) return null;

                // a type that is not abstract can be read as itself, and answers for itself whatever its
                // sub-types do; an abstract one is only ever read as those. With no constructor to call
                // there is no answer, which is PBN0015's error rather than ours
                if (!(type.IsAbstract ? constructedSubTypes.All(HasParameterlessConstructor) : HasParameterlessConstructor(type))
                    || IsAssignedHere(member, ref constructed, construct: true)) return null;

                if (!type.IsAbstract) return "nothing assigns it when protobuf-net constructs the instance";

                // none in sight is no answer either: what the type is read as is not known here
                return FirstWithout(member, constructedBelow ??= AssignedBelow(constructedSubTypes, construct: true)) is { } subType
                    ? $"nothing assigns it when protobuf-net constructs the sub-type '{subType.Name}'"
                    : null;
            }

            // whether the parameterless constructor undoes whatever an initializer, or one it chains to, did:
            // `private Foo() { Items = null!; }`, there for the serializer and to silence CS8618. An
            // abstract type's is not the last to run
            bool IsNulledByConstructor(ISymbol member)
                => !type.IsAbstract && (nulled ??= NulledByConstructor(type, context.CancellationToken)).Contains(member.Name);

            // PBN0029
            void ReportIfInitializerLosesNull(ISymbol member, ITypeSymbol memberType, Location location)
            {
                // only where the initializer runs, on a member that is written, and where nothing else
                // tracks presence: {Name}Specified does, being assigned on read, but ShouldSerialize{Name}
                // only decides the write. A collection that is not null-wrapped writes null and empty
                // alike - as nothing - so one comes back as the other with or without the initializer.
                // For an override, all of that is up to the property it overrides, but for the initializer
                var written = WrittenAs(member);
                if (!initializerRuns || !HasProtoBufAttribute(written, nameof(ProtoMemberAttribute))
                    || (!ReferenceEquals(written, member) && !IsProtoSubType(type))
                    || (IsRepeated(memberType) && !HasProtoBufAttribute(written, nameof(NullWrappedCollectionAttribute)))
                    || !HasNonNullInitializer(member, context.SemanticModel, context.CancellationToken)
                    || HasSpecifiedProperty(written.ContainingType, member.Name)) return;

                // only a callback that runs before the fields are read can put the null back - or, where
                // the initializer only runs as part of a sub-type, each of those sub-types can
                bool readAsSubTypes = (type.IsAbstract || skipsItself) && constructedSubTypes.Count != 0;
                bool isReset = IsAssignedHere(member, ref reset, construct: false, beforeReadOnly: true)
                    || (readAsSubTypes && FirstWithout(member, resetBelow ??= AssignedBelow(constructedSubTypes, construct: false, beforeReadOnly: true)) is null);

                // which leaves a declared default with nothing to restore it: that value is not written
                // either, so it is now what comes back as null
                if (isReset && !(IsDeclaredDefaultApplied(written, memberType)
                    && (readAsSubTypes ? constructedSubTypes : [type]).Any(read
                        => ResetBetween(read, member.IsOverride ? null : type.BaseType, context.CancellationToken).Contains(member.Name)))) return;

                bool declaredDefault = isReset || HasDeclaredDefault(written);
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NullableMemberInitialized,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        isReset
                            ? "a callback resets it to null on deserialize, and [DefaultValue] keeps its declared value from being written, so that value comes back as null"
                            : "its initializer gives it a value; null is not written, so a null comes back as that value"
                                + (memberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableValue
                                    && HasProtoBufAttribute(written, nameof(NullWrappedValueAttribute)) && WrapsZeroAsEmpty(nullableValue.TypeArguments[0])
                                    ? ", as does a zero or false, which [NullWrappedValue] writes as an empty wrapper"
                                    : ""),
                        isReset ? "remove the [DefaultValue]" : DescribeNullableFixes(declaredDefault, IsAssignableAfterConstruction(member)),
                    },
                    additionalLocations: null,
                    properties: declaredDefault
                        ? DiagnosticPropertiesBuilder.Create()
                            .Add(NullableMemberDeclaredDefaultKey, "true")
                            .Add(NullableMemberResetKey, isReset ? "true" : "false")
                            .Build()
                        : null
                ));
            }

            // PBN0030
            void ReportIfLeftNull(ISymbol member, IFieldSymbol storage, Location location)
            {
                if (WhyNotConstructed(member) is not { } reason) return;

                // IsWritten does not see every way that an override can be written, so it is not told otherwise
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NonNullableMemberLeftNull,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        reason,
                        member.IsOverride || IsWritten(member, storage) ? "it is null whenever the payload does not carry it" : "it is not serialized, so it is null after every deserialize",
                        DescribeFixes(member, constructed: false, hasProtoMember: false),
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
                if (HasProtoBufAttribute(WrittenAs(member), nameof(NullWrappedCollectionAttribute))) return;

                var notConstructed = WhyNotConstructed(member);
                if ((notConstructed ?? WhyConstructedNull(member, storage)) is not { } reason) return;

                // [NullWrappedCollection] is only offered where [ProtoMember] says the member is written:
                // conservative, since ImplicitFields and [DataMember] write it too
                bool hasProtoMember = HasProtoBufAttribute(member, nameof(ProtoMemberAttribute));
                bool isConstructed = notConstructed is null;
                bool isNulled = isConstructed && IsNulledByConstructor(member);
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor: DataContractAnalyzer.NonNullableCollectionLeftNull,
                    location: location,
                    messageArgs: new object[]
                    {
                        member.Name,
                        reason,
                        DescribeFixes(member, isConstructed, hasProtoMember, isNulled),
                    },
                    additionalLocations: null,
                    // an initializer would be undone by a constructor that sets the member to null
                    properties: DiagnosticPropertiesBuilder.Create()
                        .Add(CollectionLeftNullConstructedKey, isConstructed && !isNulled ? "true" : "false")
                        .Add(CollectionLeftNullHasProtoMemberKey, hasProtoMember ? "true" : "false")
                        .Build()
                ));
            }
        }

        // whether protobuf-net writes the member, as MetaType decides it: named by [ProtoMember] or
        // [ProtoPartialMember]; by ImplicitFields, under which no other family counts; or by the
        // attributes of whichever other family the type belongs to. AllFields goes by the field, so for
        // an auto-property by its storage, which the attributes on the property say nothing about
        private bool IsWritten(ISymbol member, IFieldSymbol storage)
        {
            if (_members is not null && _members.Any(written => written.MemberName == member.Name || written.MemberName == storage.Name))
            {
                return true;
            }

            // an override is written by the level that declares the property, through the override
            if (!ReferenceEquals(WrittenAs(member), member) && IsProtoSubType(member.ContainingType))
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
                ImplicitFields.None => !HasFlag(DataContractContextFlags.UseProtoMembersOnly) && IsWrittenByOtherFamily(),
                // a property goes by its getter, whatever the setter is
                ImplicitFields.AllPublic => !IsNonSerialized(serialized)
                    && (member is IPropertySymbol property ? property.GetMethod : member) is { DeclaredAccessibility: Accessibility.Public },
                _ => !IsNonSerialized(serialized),
            };

            // on a [DataContract], [DataMember]; on an [XmlType], [XmlElement] or [XmlArray], unless
            // [XmlIgnore] - each with an Order to be the field number, or InferTagFromName to supply one
            bool IsWrittenByOtherFamily()
            {
                bool dataMember = false, xmlMember = false, xmlIgnored = false;
                foreach (var attrib in serialized.GetAttributes())
                {
                    if (attrib.AttributeClass is not { } ac) continue;
                    switch (ac.Name)
                    {
                        case "DataMemberAttribute" when ac.InNamespace("System", "Runtime", "Serialization"):
                            dataMember = HasFlag(DataContractContextFlags.IsDataContract) && HasFieldNumber(attrib);
                            break;
                        case "XmlElementAttribute" or "XmlArrayAttribute" when ac.InNamespace("System", "Xml", "Serialization"):
                            xmlMember |= HasFlag(DataContractContextFlags.IsXmlType) && HasFieldNumber(attrib);
                            break;
                        case "XmlIgnoreAttribute" when ac.InNamespace("System", "Xml", "Serialization"):
                            xmlIgnored = true;
                            break;
                    }
                }
                return dataMember || (xmlMember && !xmlIgnored);
            }

            bool HasFieldNumber(AttributeData attrib) => HasFlag(DataContractContextFlags.InferTagFromName)
                || (attrib.TryGetInt32ByName("Order", out var order) && order > 0);

            static bool IsNonSerialized(ISymbol symbol) =>
                symbol
                    .GetAttributes()
                    .Any(attrib =>
                        attrib.AttributeClass is { Name: nameof(NonSerializedAttribute) } ac
                        && ac.InNamespace(nameof(System)));
        }

        // the property whose attributes say how the member is written: for an override, the one further
        // up that carries the [ProtoMember]
        private static ISymbol WrittenAs(ISymbol member)
        {
            for (var property = member as IPropertySymbol; property is not null; property = property.OverriddenProperty)
            {
                if (HasProtoBufAttribute(property, nameof(ProtoMemberAttribute))) return property;
            }
            return member;
        }

        // which remedies apply, for the message and for the code fix: an initializer only helps when
        // a constructor runs, null-wrapping only when the member is written, and a callback is the
        // one thing that works when nothing is constructed - provided the callback may assign it. An
        // override cannot be made nullable on its own (CS8764)
        internal const string CollectionLeftNullConstructedKey = "Constructed";
        internal const string CollectionLeftNullHasProtoMemberKey = "HasProtoMember";

        private static string DescribeFixes(ISymbol member, bool constructed, bool hasProtoMember, bool nulled = false)
        {
            var fixes = new List<string> { member.IsOverride ? "declare it nullable, as well as the property it overrides" : "declare it nullable" };
            if (constructed) fixes.Add(nulled ? "initialize it there instead" : "initialize it");
            if (hasProtoMember) fixes.Add("mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format)");
            if (!constructed && IsAssignableAfterConstruction(member)) fixes.Add("restore it in a deserialization callback");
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

        // a callback already resets the member, so the initializer does no harm and only the declared
        // default has to go
        internal const string NullableMemberResetKey = "Reset";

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

        // whether protobuf-net leaves the declared value out: not where the member is always written, nor
        // where ShouldSerialize{Name} decides instead (both probed), nor on a repeated member - see
        // DeclaredDefaultIsIgnored. {Name}Specified has been ruled out before this is asked
        private static bool IsDeclaredDefaultApplied(ISymbol written, ITypeSymbol memberType)
            => HasDeclaredDefault(written) && !IsRepeated(memberType)
                && !HasShouldSerializeMethod(written.ContainingType, written.Name)
                && !written.GetAttributes().Any(attrib => attrib.AttributeClass is { Name: nameof(ProtoMemberAttribute) } ac && ac.InProtoBufNamespace()
                    && attrib.TryGetBooleanByName(nameof(ProtoMemberAttribute.IsRequired), out var required) && required);

        // The concrete types below this one, through [ProtoInclude] at any depth: those whose own
        // SkipConstructor means they are read without being constructed, and those constructed as usual.
        // Only [ProtoInclude] is visible here: a sub-type linked by [ProtoSubType], or added at run time
        // with AddSubType, is missed.
        private static (List<INamedTypeSymbol> Skipping, List<INamedTypeSymbol> Constructed) WalkSubTypes(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            List<INamedTypeSymbol> skipping = [], constructed = [];
            var seen = new HashSet<ISymbol>([type], SymbolEqualityComparer.Default);
            var pending = new Stack<INamedTypeSymbol>([type]);
            while (pending.Count != 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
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

        // What the levels from one type up to another - or all the way up - assign by name, whatever the
        // payload carries: in the root's deserialization callback, or an override of it, and, where the
        // instance is constructed, in a constructor. A callback is the one thing that restores a member
        // however the instance was made, since it runs on the new instance before or after the fields are
        // read - or, with beforeReadOnly, only before, which is the one point where resetting a member to
        // null still lets the payload decide. `Items ??= new();` in an after-callback is the idiomatic
        // form. Matched by name, as IsAssignedInInstanceConstructor is, since this only ever suppresses a
        // warning.
        private static HashSet<string> AssignedBetween(INamedTypeSymbol from, INamedTypeSymbol? to, bool construct, bool beforeReadOnly, CancellationToken cancellationToken)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var level in LevelsBetween(from, to, cancellationToken))
            {
                foreach (var member in level.GetMembers())
                {
                    switch (member)
                    {
                        case IMethodSymbol { MethodKind: MethodKind.Ordinary } method when RunsOnDeserialize(method, beforeReadOnly):
                            foreach (var reference in Implementation(method).DeclaringSyntaxReferences)
                            {
                                // resetting to null is what a before-callback is asked about
                                CollectAssigned(reference.GetSyntax(cancellationToken), level, names, cancellationToken, nullCounts: beforeReadOnly);
                            }
                            break;
                        // an override has storage of its own, which is what is then read, and which is
                        // reported where it is declared; what is being asked about is the overridden one
                        case IPropertySymbol { IsOverride: true } property when to is not null:
                            names.Add(property.Name);
                            break;
                    }
                }

                // protobuf-net calls the parameterless constructor of the type it creates; which one that
                // reaches, further up or by way of `: this(...)`, is not followed, so any of them counts
                if (!construct) continue;
                var called = ReferenceEquals(level, from) && !from.IsAbstract
                    ? level.InstanceConstructors.FirstOrDefault(ctor => ctor.Parameters.IsEmpty) : null;
                if (called is null || !CollectAssignedByConstructor(called, level, names, cancellationToken))
                {
                    foreach (var ctor in level.InstanceConstructors) CollectAssignedByConstructor(ctor, level, names, cancellationToken);
                }
            }
            return names;
        }

        // What a callback sets to null before the fields are read, and none of them to anything else, from
        // one type up to another. As with NulledByConstructor this causes a warning, where AssignedBetween
        // only suppresses one: so a callback that is overridden further down is only taken to run where
        // the override that does is sure to call it
        private static HashSet<string> ResetBetween(INamedTypeSymbol from, INamedTypeSymbol? to, CancellationToken cancellationToken)
        {
            HashSet<string> reset = new(StringComparer.Ordinal), assigned = new(StringComparer.Ordinal);
            var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            foreach (var level in LevelsBetween(from, to, cancellationToken))
            {
                foreach (var method in level.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.MethodKind != MethodKind.Ordinary || !RunsOnDeserialize(method, beforeReadOnly: false)) continue;
                    bool runs = !overridden.Contains(method), callsBase = false;
                    foreach (var reference in Implementation(method).DeclaringSyntaxReferences)
                    {
                        if (reference.GetSyntax(cancellationToken) is not MethodDeclarationSyntax declaration) continue;
                        if (runs && RunsOnDeserialize(method, beforeReadOnly: true)) CollectNulled(declaration, reset, maybeValueType: true);
                        callsBase |= runs && SureToRun(declaration).Any(expression => expression is InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax } called,
                            ArgumentList.Arguments: { } arguments
                        } && arguments.Count == method.Parameters.Length && called.Name.Identifier.ValueText == method.Name);
                        CollectAssigned(declaration, level, assigned, cancellationToken);
                    }
                    if (method.OverriddenMethod is { } above && !callsBase) overridden.Add(above);
                }
            }
            reset.ExceptWith(assigned);
            return reset;
        }

        // a type and what it derives from, up to but not including another - or all the way up; what is
        // above a type from another assembly has no source to look at either
        private static IEnumerable<INamedTypeSymbol> LevelsBetween(INamedTypeSymbol from, INamedTypeSymbol? to, CancellationToken cancellationToken)
        {
            for (INamedTypeSymbol? level = from;
                level is { DeclaringSyntaxReferences.IsEmpty: false } && !SymbolEqualityComparer.Default.Equals(level.OriginalDefinition, to?.OriginalDefinition);
                level = level.BaseType)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return level;
            }
        }

        // a partial method is found by its defining part, and the body is in the other one
        private static IMethodSymbol Implementation(IMethodSymbol method) => method.PartialImplementationPart ?? method;

        private static bool HasParameterlessConstructor(INamedTypeSymbol type)
            => type.InstanceConstructors.Any(ctor => ctor.Parameters.IsEmpty);

        // What the parameterless constructor sets to null, and to nothing else.
        private static HashSet<string> NulledByConstructor(INamedTypeSymbol type, CancellationToken cancellationToken)
        {
            HashSet<string> nulled = new(StringComparer.Ordinal), assigned = new(StringComparer.Ordinal);
            if (type.InstanceConstructors.FirstOrDefault(ctor => ctor.Parameters.IsEmpty) is not { } called) return nulled;
            foreach (var reference in Implementation(called).DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(cancellationToken) is not ConstructorDeclarationSyntax declaration) continue;
                CollectNulled(declaration, nulled);
                if (nulled.Count != 0) CollectAssigned(declaration, type, assigned, cancellationToken);
            }
            nulled.ExceptWith(assigned);
            return nulled;
        }

        // What a constructor or callback sets to null, by name: `x = null;`, and both of `x = y = null;`
        private static void CollectNulled(BaseMethodDeclarationSyntax declaration, HashSet<string> names, bool maybeValueType = false)
        {
            foreach (var expression in SureToRun(declaration))
            {
                for (var assignment = expression as AssignmentExpressionSyntax;
                    assignment?.IsKind(SyntaxKind.SimpleAssignmentExpression) == true;
                    assignment = assignment.Right as AssignmentExpressionSyntax)
                {
                    if (IsNullLiteral(assignment.Right, maybeValueType) && TargetName(assignment.Left) is { } name) names.Add(name);
                }
            }
        }

        // The statements of a constructor or callback that run whenever it does: not one in a branch, nor
        // in a lambda, nor after one that may return. For what causes a warning, rather than suppressing one
        private static IEnumerable<ExpressionSyntax> SureToRun(BaseMethodDeclarationSyntax declaration) => declaration switch
        {
            { Body: { } body } => body.Statements
                .TakeWhile(statement => !statement.DescendantNodesAndSelf(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                    .Any(node => node is ReturnStatementSyntax))
                .OfType<ExpressionStatementSyntax>().Select(statement => statement.Expression),
            { ExpressionBody: { } body } => [body.Expression],
            _ => [], // extern
        };

        // as IsSpelledOutNull has it, but read off the syntax: a constructor can be in any file, where there
        // is no semantic model to ask. What is asked about is a reference, unless maybeValueType: on an
        // `int?` a `default(int)` is a zero, and so is a `default` passedOn from an `int` it is assigned to
        // first - where a null can only have been passed on by something that can hold one
        private static bool IsNullLiteral(ExpressionSyntax value, bool maybeValueType = false, bool passedOn = false) => value switch
        {
            PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppressed => IsNullLiteral(suppressed.Operand, maybeValueType, passedOn),
            ParenthesizedExpressionSyntax parenthesized => IsNullLiteral(parenthesized.Expression, maybeValueType, passedOn),
            CastExpressionSyntax cast => (!maybeValueType || cast.Type is NullableTypeSyntax) && IsNullLiteral(cast.Expression, maybeValueType),
            DefaultExpressionSyntax typed => !maybeValueType || typed.Type is NullableTypeSyntax,
            AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } chained => IsNullLiteral(chained.Right, maybeValueType, passedOn: true),
            _ => value.IsKind(SyntaxKind.NullLiteralExpression) || (value.IsKind(SyntaxKind.DefaultLiteralExpression) && !(maybeValueType && passedOn)),
        };

        // false where the constructor chains to another of the same type, which may assign more
        private static bool CollectAssignedByConstructor(IMethodSymbol ctor, INamedTypeSymbol type, HashSet<string> names, CancellationToken cancellationToken)
        {
            bool complete = true;
            foreach (var reference in Implementation(ctor).DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(cancellationToken) is ConstructorDeclarationSyntax declaration)
                {
                    CollectAssigned(declaration, type, names, cancellationToken);
                    complete &= declaration.Initializer?.IsKind(SyntaxKind.ThisConstructorInitializer) != true;
                }
                else
                {
                    // a primary constructor, declared by the type itself: a positional record's assigns
                    // the members named after its parameters
                    foreach (var parameter in ctor.Parameters) names.Add(parameter.Name);
                }
            }
            return complete;
        }

        // whether a property's getter is the author's own code rather than the compiler's
        private static bool HasGetterBody(ISymbol member, CancellationToken cancellationToken)
            => member is IPropertySymbol { GetMethod: { } getter } && HasBody(getter, cancellationToken);

        private static bool HasBody(IMethodSymbol accessor, CancellationToken cancellationToken)
            => Implementation(accessor).DeclaringSyntaxReferences.Any(reference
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

            return value.SyntaxTree == model.SyntaxTree
                && model.GetOperation(value, cancellationToken) is { } operation
                && IsNull(operation);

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

        // Only the hierarchy root's callbacks run - TypeSerializer checks IsRootType - so on a sub-type a
        // method counts only by overriding one the root declares: one first declared further down is never
        // called, overridden or not (probed). The overridden one first, as that is normally the root's
        private static bool RunsOnDeserialize(IMethodSymbol method, bool beforeReadOnly)
            => (method.OverriddenMethod is { } overridden && RunsOnDeserialize(overridden, beforeReadOnly))
                || (IsDeserializationCallback(method, beforeReadOnly) && !IsProtoSubType(method.ContainingType));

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
        // `base.x = ...` (so `??=` too, but not `new Other { x = ... }`), each element of a tuple
        // deconstruction, an `out` or `ref` argument, and whatever [MemberNotNull] promises for a helper
        // it calls or a property setter it assigns through - which is how nullable-aware code initializes
        // from a helper, and the compiler accepts it as initialized. A spelled-out null assigns nothing,
        // except to a before-callback, which is there to do just that - but the setter it goes through
        // still runs, and one with a body of its own may well store something else, as in C# 14's
        // `set => field = value ?? [];`.
        private static void CollectAssigned(SyntaxNode body, INamedTypeSymbol type, HashSet<string> names, CancellationToken cancellationToken, bool nullCounts = false)
        {
            foreach (var node in body.DescendantNodes())
            {
                switch (node)
                {
                    case AssignmentExpressionSyntax { Parent: not InitializerExpressionSyntax } assignment:
                        AddTarget(assignment.Left, isNull: !nullCounts && IsNullLiteral(assignment.Right));
                        break;
                    case ArgumentSyntax argument when argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword):
                        AddTarget(argument.Expression);
                        break;
                    case InvocationExpressionSyntax invocation when TargetName(invocation.Expression) is { } called:
                        foreach (var method in MembersNamed(called).OfType<IMethodSymbol>()) AddMemberNotNull(method);
                        break;
                }
            }

            void AddTarget(ExpressionSyntax target, bool isNull = false)
            {
                if (target is TupleExpressionSyntax tuple)
                {
                    foreach (var argument in tuple.Arguments) AddTarget(argument.Expression);
                }
                else if (TargetName(target) is { } name)
                {
                    if (!isNull) names.Add(name);
                    foreach (var property in MembersNamed(name).OfType<IPropertySymbol>())
                    {
                        if (property.SetMethod is not { } setter) continue;
                        if (isNull && HasBody(setter, cancellationToken)) names.Add(name);
                        AddMemberNotNull(setter);
                    }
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

            void AddMemberNotNull(IMethodSymbol method)
            {
                foreach (var attrib in method.GetAttributes())
                {
                    if (attrib.AttributeClass is not { Name: "MemberNotNullAttribute" } ac
                        || !ac.InNamespace("System", "Diagnostics", "CodeAnalysis")
                        || attrib.ConstructorArguments.Length != 1) continue;
                    var arg = attrib.ConstructorArguments[0];
                    if (arg.IsNull) continue; // whose Values are not even empty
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
