using ProtoBuf.Reflection;
using ProtoBuf.Reflection.Internal;
using System;
using System.Collections.Generic;

namespace Google.Protobuf.Reflection
{
    partial class FileDescriptorProto
    {
        [Flags]
        internal enum FeatureTarget
        {
            None = 0,
            File = 1 << 0,
            ExtensionRange = 1 << 1,
            Message = 1 << 2,
            Field = 1 << 3,
            Oneof = 1 << 4,
            Enum = 1 << 5,
            EnumEntry = 1 << 6,
            Service = 1 << 7,
            Method = 1 << 8,
        }

        /// <summary>
        /// The rules protoc enforces around editions features: which targets each feature may be
        /// set on, which editions it exists in, the shapes that cannot state presence, and the
        /// consequences of the resolved features (open enums need a zero, implicit presence
        /// cannot have defaults, naming style, symbol visibility). Runs after feature and type
        /// resolution; message texts follow the gist of protoc's own.
        /// </summary>
        internal void ValidateFeatures(ParserContext ctx)
        {
            var isEditions = Syntax == SyntaxEditions;

            CheckFeatureUse(ctx, Options?.Features, FeatureTarget.File, "file", FirstToken);
            CheckBuiltInOptionLifetimes(ctx);
            foreach (var message in MessageTypes) ValidateMessage(ctx, message, isEditions);
            foreach (var @enum in EnumTypes) ValidateEnum(ctx, @enum, isEditions);
            foreach (var extension in Extensions) ValidateField(ctx, extension, isEditions, insideOneof: false);
            foreach (var service in Services)
            {
                CheckFeatureUse(ctx, service.Options?.Features, FeatureTarget.Service, $"service '{service.Name}'", FirstToken);
                var svcFeatures = ResolvedFeatures.Apply(service.Options?.Features);
                CheckName(ctx, svcFeatures, service.Name, NameStyle.TitleCase, "service", FirstToken);
                foreach (var method in service.Methods)
                {
                    CheckFeatureUse(ctx, method.Options?.Features, FeatureTarget.Method, $"method '{method.Name}'", FirstToken);
                    var methodFeatures = svcFeatures.Apply(method.Options?.Features);
                    CheckName(ctx, methodFeatures, method.Name, NameStyle.TitleCase, "method", FirstToken);
                }
            }
            if (!string.IsNullOrEmpty(Package))
            {
                // protoc checks the dotted name as a whole, with '.' allowed, not each segment
                CheckName(ctx, ResolvedFeatures, Package, NameStyle.LowerSnakeCase, "package", FirstToken);
            }
        }

        private void ValidateMessage(ParserContext ctx, DescriptorProto message, bool isEditions)
        {
            CheckFeatureUse(ctx, message.Options?.Features, FeatureTarget.Message, $"message '{message.Name}'", message.SourceLocation);
            CheckName(ctx, message.ResolvedFeatures, message.Name, NameStyle.TitleCase, "message", message.SourceLocation);
            CheckStrictNestedExport(ctx, message, message.Visibility, message.Name, "message", message.SourceLocation);

            int realOneofs = 0;
            for (int i = 0; i < message.OneofDecls.Count; i++)
            {
                var oneof = message.OneofDecls[i];
                CheckFeatureUse(ctx, oneof.Options?.Features, FeatureTarget.Oneof, $"oneof '{oneof.Name}'", message.SourceLocation);
                var oneofFeatures = message.ResolvedFeatures.Apply(oneof.Options?.Features);
                CheckName(ctx, oneofFeatures, oneof.Name, NameStyle.LowerSnakeCase, "oneof", message.SourceLocation);
                CheckCollision(ctx, oneofFeatures, message, oneof.Name, "oneof", message.SourceLocation);

                // a synthetic oneof (proto3 'optional') is not a real oneof, and protoc does not count it
                int members = 0;
                bool synthetic = false;
                foreach (var field in message.Fields)
                {
                    if (field.ShouldSerializeOneofIndex() && field.OneofIndex == i)
                    {
                        members++;
                        synthetic |= field.Proto3Optional;
                    }
                }
                if (!synthetic)
                {
                    realOneofs++;
                    CheckLimit(ctx, oneofFeatures, members, ProtoLimitFieldsPerOneof, "oneof", oneof.Name, "fields", message.SourceLocation);
                }
            }
            CheckLimit(ctx, message.ResolvedFeatures, message.Fields.Count, ProtoLimitFieldsPerMessage, "message", message.Name, "fields", message.SourceLocation);
            CheckLimit(ctx, message.ResolvedFeatures, realOneofs, ProtoLimitOneofsPerMessage, "message", message.Name, "oneofs", message.SourceLocation);

            foreach (var field in message.Fields)
            {
                bool insideOneof = field.ShouldSerializeOneofIndex() && !field.Proto3Optional;
                ValidateField(ctx, field, isEditions, insideOneof);
                CheckCollision(ctx, field.ResolvedFeatures, message, field.Name, "field", field.TypeToken);
                CheckVisibility(ctx, field);
            }
            foreach (var extension in message.Extensions) ValidateField(ctx, extension, isEditions, insideOneof: false);
            foreach (var range in message.ExtensionRanges)
            {
                CheckFeatureUse(ctx, range.Options?.Features, FeatureTarget.ExtensionRange, "extension range", message.SourceLocation);
            }
            foreach (var nested in message.NestedTypes) ValidateMessage(ctx, nested, isEditions);
            foreach (var @enum in message.EnumTypes) ValidateEnum(ctx, @enum, isEditions);
        }

        private void ValidateField(ParserContext ctx, FieldDescriptorProto field, bool isEditions, bool insideOneof)
        {
            var stated = field.Options?.Features;
            CheckFeatureUse(ctx, stated, FeatureTarget.Field, $"field '{field.Name}'", field.TypeToken);
            CheckName(ctx, field.ResolvedFeatures, field.Name, NameStyle.LowerSnakeCase, "field", field.TypeToken);

            if (stated is not null && stated.ShouldSerializefield_presence())
            {
                if (field.label == FieldDescriptorProto.Label.LabelRepeated)
                {
                    ctx.Errors.Error(field.TypeToken, "repeated fields cannot specify field presence", ErrorCode.FieldPresenceNotAllowed);
                }
                else if (insideOneof)
                {
                    ctx.Errors.Error(field.TypeToken, "oneof fields cannot specify field presence", ErrorCode.FieldPresenceNotAllowed);
                }
            }

            if (isEditions
                && field.ShouldSerializeDefaultValue()
                && field.label != FieldDescriptorProto.Label.LabelRepeated
                && field.ResolvedFeatures.FieldPresence == FeatureSet.FieldPresence.Implicit)
            {
                ctx.Errors.Error(field.TypeToken, "implicit-presence fields cannot specify a default value", ErrorCode.EditionsDefaultOnImplicit);
            }
        }

        private void ValidateEnum(ParserContext ctx, EnumDescriptorProto @enum, bool isEditions)
        {
            CheckFeatureUse(ctx, @enum.Options?.Features, FeatureTarget.Enum, $"enum '{@enum.Name}'", @enum.SourceLocation);
            CheckName(ctx, @enum.ResolvedFeatures, @enum.Name, NameStyle.TitleCase, "enum", @enum.SourceLocation);
            CheckStrictNestedExport(ctx, @enum, @enum.Visibility, @enum.Name, "enum", @enum.SourceLocation);
            CheckLimit(ctx, @enum.ResolvedFeatures, @enum.Values.Count, ProtoLimitValuesPerEnum, "enum", @enum.Name, "values", @enum.SourceLocation);
            foreach (var value in @enum.Values)
            {
                CheckFeatureUse(ctx, value.Options?.Features, FeatureTarget.EnumEntry, $"enum value '{value.Name}'", @enum.SourceLocation);
                var valueFeatures = @enum.ResolvedFeatures.Apply(value.Options?.Features);
                CheckName(ctx, valueFeatures, value.Name, NameStyle.UpperSnakeCase, "enum value", @enum.SourceLocation);
            }

            if (@enum.ResolvedFeatures.EnumType == FeatureSet.EnumType.Open
                && @enum.Values.Count != 0 && @enum.Values[0].Number != 0)
            {
                ctx.Errors.Error(@enum.SourceLocation, $"the first value of open enum '{@enum.Name}' must be zero", ErrorCode.OpenEnumFirstValueNotZero);
            }
        }

        /// <summary>
        /// A cross-file type reference must target a visible symbol: not explicitly 'local', and
        /// not local by the declaring file's default (edition 2024's EXPORT_TOP_LEVEL makes
        /// nested types local by default; LOCAL_ALL and STRICT make everything so).
        /// </summary>
        private void CheckVisibility(ParserContext ctx, FieldDescriptorProto field)
        {
            var resolved = field.ResolvedType;
            if (resolved is null) return;
            var declaringFile = GetFile(resolved);
            if (declaringFile is null || ReferenceEquals(declaringFile, this)) return;

            SymbolVisibility visibility;
            string name;
            bool nested;
            switch (resolved)
            {
                case DescriptorProto message:
                    visibility = message.Visibility;
                    name = message.Name;
                    nested = message.Parent is DescriptorProto;
                    break;
                case EnumDescriptorProto @enum:
                    visibility = @enum.Visibility;
                    name = @enum.Name;
                    nested = @enum.Parent is DescriptorProto;
                    break;
                default:
                    return;
            }

            switch (visibility)
            {
                case SymbolVisibility.VisibilityExport:
                    return;
                case SymbolVisibility.VisibilityLocal:
                    ctx.Errors.Error(field.TypeToken, $"'{name}' (defined in '{declaringFile.Name}') is explicitly marked 'local', and is not visible from '{Name}'", ErrorCode.SymbolNotVisible);
                    return;
            }

            // unset: the declaring file's default decides
            switch (declaringFile.ResolvedFeatures.DefaultSymbolVisibility)
            {
                case FeatureSet.VisibilityFeature.DefaultSymbolVisibility.ExportTopLevel when nested:
                    ctx.Errors.Error(field.TypeToken, $"'{name}' (defined in '{declaringFile.Name}') is a nested type, which defaults to 'local' in edition 2024, and is not visible from '{Name}'; mark it 'export' to opt in", ErrorCode.SymbolNotVisible);
                    break;
                case FeatureSet.VisibilityFeature.DefaultSymbolVisibility.LocalAll:
                case FeatureSet.VisibilityFeature.DefaultSymbolVisibility.Strict:
                    ctx.Errors.Error(field.TypeToken, $"'{name}' (defined in '{declaringFile.Name}') defaults to 'local', and is not visible from '{Name}'; mark it 'export' to opt in", ErrorCode.SymbolNotVisible);
                    break;
            }
        }

        private void CheckFeatureUse(ParserContext ctx, FeatureSet features, FeatureTarget target, string where, Token token)
        {
            if (features is null) return;

            Check(features.ShouldSerializefield_presence(), "field_presence", FeatureTarget.Field | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializeenum_type(), "enum_type", FeatureTarget.Enum | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializerepeated_field_encoding(), "repeated_field_encoding", FeatureTarget.Field | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializeutf8_validation(), "utf8_validation", FeatureTarget.Field | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializemessage_encoding(), "message_encoding", FeatureTarget.Field | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializejson_format(), "json_format", FeatureTarget.Message | FeatureTarget.Enum | FeatureTarget.File, Edition.Edition2023);
            Check(features.ShouldSerializeenforce_naming_style(), "enforce_naming_style",
                FeatureTarget.File | FeatureTarget.ExtensionRange | FeatureTarget.Message | FeatureTarget.Field | FeatureTarget.Oneof
                | FeatureTarget.Enum | FeatureTarget.EnumEntry | FeatureTarget.Service | FeatureTarget.Method, Edition.Edition2024);
            Check(features.ShouldSerializeDefaultSymbolVisibility(), "default_symbol_visibility", FeatureTarget.File, Edition.Edition2024);
            Check(features.ShouldSerializeEnforceProtoLimits(), "enforce_proto_limits",
                FeatureTarget.Enum | FeatureTarget.Message | FeatureTarget.Field | FeatureTarget.Oneof, Edition.Edition2026);

            void Check(bool isSet, string feature, FeatureTarget allowed, Edition introduced)
            {
                if (!isSet) return;
                if ((allowed & target) == 0)
                {
                    ctx.Errors.Error(token, $"features.{feature} cannot be set on a {where.Split(' ')[0]}", ErrorCode.FeatureInvalidTarget);
                }
                if (ctx.Edition < introduced)
                {
                    ctx.Errors.Error(token, $"features.{feature} was not introduced until edition {EditionName(introduced)}, and cannot be used here", ErrorCode.FeatureNotIntroduced);
                }
            }
        }

        /// <summary>
        /// An option, extension or enum value can declare the editions it exists in
        /// (feature_support on its descriptor); protoc checks every one that is set, in every
        /// file including proto2 and proto3 (feature_resolver.cc, ValidateSingleFeatureLifetimes).
        /// Custom options and feature extensions are checked where they are resolved; the
        /// built-in options, which are not resolved that way, are checked from a table.
        /// </summary>
        internal static void CheckLifetime(ParserContext ctx, Token token, string fullName, FieldOptions.FeatureSupport support)
        {
            if (support is null) return;
            var edition = ctx.Edition;
            if (support.ShouldSerializeEditionIntroduced() && edition < support.EditionIntroduced)
            {
                ctx.Errors.Error(token, $"{fullName} was not introduced until edition {EditionName(support.EditionIntroduced)}, and cannot be used in edition {EditionName(edition)}", ErrorCode.OptionNotIntroduced);
            }
            if (support.ShouldSerializeEditionRemoved() && edition >= support.EditionRemoved)
            {
                ctx.Errors.Error(token, $"{fullName} has been removed in edition {EditionName(support.EditionRemoved)}{(support.ShouldSerializeRemovalError() ? ": " + support.RemovalError : "")}", ErrorCode.OptionRemoved);
            }
            else if (support.ShouldSerializeEditionDeprecated() && edition >= support.EditionDeprecated)
            {
                ctx.Errors.Warn(token, $"{fullName} has been deprecated in edition {EditionName(support.EditionDeprecated)}: {support.DeprecationWarning}", ErrorCode.OptionDeprecated);
            }
        }

        /// <summary>
        /// The built-in options that declare feature_support in descriptor.proto. Kept as a table,
        /// rather than read from descriptor.proto at run time, so that nothing here reflects;
        /// <c>BuiltInOptionLifetimesMatchDescriptorProto</c> fails if it drifts from the embedded copy.
        /// </summary>
        internal static readonly OptionLifetime[] BuiltInFileOptionLifetimes =
        {
            new("java_multiple_files", Edition.EditionProto2, Edition.Edition2024,
                "This behavior is enabled by default in editions 2024 and above. To disable it, you can set `features.(pb.java).nest_in_file_class = YES` on individual messages, enums, or services."),
            new("cc_enable_arenas", null, Edition.Edition2026,
                "cc_enable_arenas is enabled by default in every edition and overrides are ignored.This option is removed in editions 2026 and above."),
        };

        internal readonly struct OptionLifetime
        {
            public OptionLifetime(string name, Edition? introduced, Edition? removed, string removalError)
            {
                Name = name;
                Introduced = introduced;
                Removed = removed;
                RemovalError = removalError;
            }
            public string Name { get; }
            public Edition? Introduced { get; }
            public Edition? Removed { get; }
            public string RemovalError { get; }
        }

        private void CheckBuiltInOptionLifetimes(ParserContext ctx)
        {
            var options = Options;
            if (options is null) return;
            foreach (var lifetime in BuiltInFileOptionLifetimes)
            {
                bool isSet = lifetime.Name switch
                {
                    "java_multiple_files" => options.ShouldSerializeJavaMultipleFiles(),
                    "cc_enable_arenas" => options.ShouldSerializeCcEnableArenas(),
                    _ => false,
                };
                if (!isSet) continue;
                var support = new FieldOptions.FeatureSupport();
                if (lifetime.Introduced is { } i) support.EditionIntroduced = i;
                if (lifetime.Removed is { } r) support.EditionRemoved = r;
                if (lifetime.RemovalError is not null) support.RemovalError = lifetime.RemovalError;
                CheckLifetime(ctx, FirstToken, "google.protobuf.FileOptions." + lifetime.Name, support);
            }
        }

        private static string EditionName(Edition edition) => edition switch
        {
            Edition.Edition2023 => "2023",
            Edition.Edition2024 => "2024",
            Edition.Edition2026 => "2026",
            Edition.EditionProto2 => "PROTO2",
            Edition.EditionProto3 => "PROTO3",
            Edition.EditionUnstable => "UNSTABLE",
            _ => edition.ToString(),
        };

        private enum NameStyle
        {
            TitleCase,
            LowerSnakeCase,
            UpperSnakeCase,
        }

        /// <summary>
        /// The style guide's naming rules, as protoc applies them under STYLE2024 and STYLE2026
        /// (naming_style.cc): ASCII only; snake-case names may not lead or trail with an underscore,
        /// nor follow one with anything but a letter; a lower_snake_case name may contain '.', which
        /// is what lets the package be checked as one name.
        /// </summary>
        private void CheckName(ParserContext ctx, in ParsedFeatures features, string name, NameStyle style, string kind, Token token)
        {
            if (!features.EnforcesNamingStyle) return;
            if (string.IsNullOrEmpty(name)) return;

            string problem = style switch
            {
                NameStyle.TitleCase => TitleCaseProblem(name),
                NameStyle.LowerSnakeCase => SnakeCaseProblem(name, upper: false),
                _ => SnakeCaseProblem(name, upper: true),
            };
            if (problem is not null)
            {
                ctx.Errors.Error(token, $"{kind} name '{name}' {problem} (features.enforce_naming_style = STYLE_LEGACY can be used to opt out)", ErrorCode.NamingStyle);
            }

            static string TitleCaseProblem(string name)
            {
                foreach (var c in name)
                {
                    if (!IsAsciiLetterOrDigit(c)) return "should be TitleCase";
                }
                return name[0] is >= 'A' and <= 'Z' ? null : "should begin with a capital letter";
            }

            static string SnakeCaseProblem(string name, bool upper)
            {
                foreach (var c in name)
                {
                    bool ok = c is >= '0' and <= '9' or '_'
                        || (upper ? c is >= 'A' and <= 'Z' : c is >= 'a' and <= 'z' or '.');
                    if (!ok) return upper ? "should be UPPER_SNAKE_CASE" : "should be lower_snake_case";
                }
                if (upper ? name[0] is not (>= 'A' and <= 'Z') : name[0] is not (>= 'a' and <= 'z'))
                {
                    return upper ? "should begin with an upper case letter" : "should begin with a lower case letter";
                }
                if (name[0] == '_' || name[name.Length - 1] == '_') return "contains style violating underscores";
                for (int i = 1; i < name.Length; i++)
                {
                    if (name[i - 1] == '_' && !IsAsciiLetter(name[i])) return "contains style violating underscores";
                }
                return null;
            }

            static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
            static bool IsAsciiLetterOrDigit(char c) => IsAsciiLetter(c) || c is >= '0' and <= '9';
        }

        private static readonly string[] s_CollisionPrefixes = { "has_", "get_", "set_", "clear_" };

        /// <summary>
        /// STYLE2026 only: a field or oneof whose name is another field's or oneof's name with an
        /// accessor prefix (has_, get_, set_, clear_) or a _value suffix collides in generated code,
        /// as does any field or oneof named 'descriptor' (naming_style.cc, IsValidFieldNonCollisionName).
        /// </summary>
        private void CheckCollision(ParserContext ctx, in ParsedFeatures features, DescriptorProto message, string name, string kind, Token token)
        {
            if (features.EnforceNamingStyle != FeatureSet.EnforceNamingStyle.Style2026) return;
            if (string.IsNullOrEmpty(name)) return;

            const string OptOut = " (features.enforce_naming_style = STYLE2024 can be used to opt out)";
            if (name == "descriptor")
            {
                ctx.Errors.Error(token, $"{kind} name '{name}' should not be 'descriptor', which collides in generated code{OptOut}", ErrorCode.NamingCollision);
                return;
            }
            foreach (var prefix in s_CollisionPrefixes)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal) && HasFieldOrOneof(message, name.Substring(prefix.Length)))
                {
                    ctx.Errors.Error(token, $"{kind} name '{name}' should not begin with '{prefix}' when a field or oneof named '{name.Substring(prefix.Length)}' exists, which collides in generated code{OptOut}", ErrorCode.NamingCollision);
                    return;
                }
            }
            const string Suffix = "_value";
            if (name.EndsWith(Suffix, StringComparison.Ordinal) && HasFieldOrOneof(message, name.Substring(0, name.Length - Suffix.Length)))
            {
                ctx.Errors.Error(token, $"{kind} name '{name}' should not end with '{Suffix}' when a field or oneof named '{name.Substring(0, name.Length - Suffix.Length)}' exists, which collides in generated code{OptOut}", ErrorCode.NamingCollision);
            }

            static bool HasFieldOrOneof(DescriptorProto message, string name)
            {
                foreach (var field in message.Fields)
                {
                    if (field.Name == name) return true;
                }
                foreach (var oneof in message.OneofDecls)
                {
                    if (oneof.Name == name) return true;
                }
                return false;
            }
        }

        // PROTO_LIMITS2026 (descriptor.h, kLimit2026*)
        private const int ProtoLimitFieldsPerMessage = 1500, ProtoLimitOneofsPerMessage = 1000,
            ProtoLimitFieldsPerOneof = 1200, ProtoLimitValuesPerEnum = 1700;

        private void CheckLimit(ParserContext ctx, in ParsedFeatures features, int count, int limit, string kind, string name, string what, Token token)
        {
            if (features.EnforceProtoLimits != FeatureSet.ProtoLimitsFeature.EnforceProtoLimits.ProtoLimits2026) return;
            if (count > limit)
            {
                ctx.Errors.Error(token, $"{kind} '{name}' should not contain more than {limit} {what} (features.enforce_proto_limits = LEGACY_NO_EXPLICIT_LIMITS can be used to opt out)", ErrorCode.ProtoLimitExceeded);
            }
        }

        /// <summary>
        /// Under STRICT, a nested type cannot be marked 'export' (symbol_checker.cc). The one
        /// exception is the namespacing pattern: an exported enum nested in a top-level message
        /// that is local and whose only reserved range is 1 to max.
        /// </summary>
        private void CheckStrictNestedExport(ParserContext ctx, object type, SymbolVisibility visibility, string name, string kind, Token token)
        {
            if (visibility != SymbolVisibility.VisibilityExport) return;
            var parent = type switch
            {
                DescriptorProto message => message.Parent as DescriptorProto,
                EnumDescriptorProto @enum => @enum.Parent as DescriptorProto,
                _ => null,
            };
            if (parent is null) return; // top-level: may be exported
            if (ResolvedFeatures.DefaultSymbolVisibility != FeatureSet.VisibilityFeature.DefaultSymbolVisibility.Strict) return;

            if (type is EnumDescriptorProto && IsEnumNamespaceMessage(parent)) return;

            ctx.Errors.Error(token, kind == "enum"
                ? $"'{name}' is a nested enum and cannot be marked 'export' under STRICT default_symbol_visibility; move it to the top level, or namespace it as 'local message Outer {{ export enum {name} {{...}} reserved 1 to max; }}'"
                : $"'{name}' is a nested message and cannot be marked 'export' under STRICT default_symbol_visibility; move it to the top level to export it", ErrorCode.NestedExportNotAllowed);

            bool IsEnumNamespaceMessage(DescriptorProto container)
            {
                if (container.Parent is DescriptorProto) return false; // must be top-level
                bool local = container.Visibility == SymbolVisibility.VisibilityLocal
                    || container.Visibility == SymbolVisibility.VisibilityUnset; // STRICT defaults to local
                if (!local || container.ReservedRanges.Count != 1) return false;
                var range = container.ReservedRanges[0];
                return range.Start == 1 && range.End == FieldDescriptorProto.DefaultMaxField + 1;
            }
        }
    }
}
