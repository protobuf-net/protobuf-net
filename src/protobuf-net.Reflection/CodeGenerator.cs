using Google.Protobuf.Reflection;
using ProtoBuf.Reflection.Internal;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ProtoBuf.Reflection
{
    /// <summary>
    /// Abstract root for a general purpose code-generator
    /// </summary>
    /// <summary>
    /// How generated messages should deal with the possibility of unknown sub-types.
    /// </summary>
    /// <remarks>
    /// protobuf has no inheritance, so a generated message is never really sub-typed - but a
    /// generated message is a <c>partial class</c>, so the C# type system cannot know that, and
    /// protobuf-net emits a per-message runtime check that can never fire. These are the ways to
    /// say so at generation time.
    /// </remarks>
    public enum UnknownSubTypeHandling
    {
        /// <summary>
        /// Generate ordinary (non-sealed) messages, checked at run time. Derived instances are
        /// rejected with an exception rather than serialized as the base type.
        /// </summary>
        Default = 0,
        /// <summary>
        /// Generate <c>sealed</c> messages. The check is elided because a sub-type cannot exist,
        /// so this changes no behaviour at all - but it stops consumers deriving from the
        /// generated types, which is a source-breaking change for anyone who does.
        /// </summary>
        Sealed = 1,
        /// <summary>
        /// Generate ordinary messages carrying
        /// <see cref="ProtoContractAttribute.IgnoreUnknownSubTypes"/>. The check is elided and
        /// deriving still compiles - but a derived instance is then silently serialized as the
        /// base type instead of throwing.
        /// </summary>
        Ignore = 2,
    }

    public abstract class CodeGenerator
    {
        /// <summary>
        /// The logical name of this code generator
        /// </summary>
        public abstract string Name { get; }
        /// <summary>
        /// Get a string representation of the instance
        /// </summary>
        public override string ToString() => Name;

        /// <summary>
        /// Execute the code generator against a FileDescriptorSet, yielding a sequence of files
        /// </summary>
        public IEnumerable<CodeFile> Generate(FileDescriptorSet set, NameNormalizer? normalizer) => Generate(set, normalizer, null);

        /// <summary>
        /// Execute the code generator against a FileDescriptorSet, yielding a sequence of files
        /// </summary>
        public abstract IEnumerable<CodeFile> Generate(FileDescriptorSet set, NameNormalizer? normalizer = null, Dictionary<string, string>? options = null);

        /// <summary>
        /// Eexecute this code generator against a code file
        /// </summary>
        public CompilerResult Compile(CodeFile file) => Compile(new[] { file });
        /// <summary>
        /// Eexecute this code generator against a set of code file
        /// </summary>
        public CompilerResult Compile(params CodeFile[] files)
        {
            var set = new FileDescriptorSet();
            foreach (var file in files)
            {
                using var reader = new StringReader(file.Text);
#if DEBUG_COMPILE
                Console.WriteLine($"Parsing {file.Name}...");
#endif
                set.Add(file.Name, true, reader);
            }
            set.Process();
            var results = new List<CodeFile>();

            try
            {
                results.AddRange(Generate(set));
            }
            catch (Exception ex)
            {
                var errorCode = ex is ParserException pe ? pe.ErrorCode : ErrorCode.Undefined;
                set.Errors.Add(new Error(default, ex.Message, true, errorCode));
            }
            var errors = set.GetErrors();

            return new CompilerResult(errors, results.ToArray());
        }
    }
    /// <summary>
    /// Abstract base class for a code generator that uses a visitor pattern
    /// </summary>
    public abstract partial class CommonCodeGenerator : CodeGenerator
    {
        private Access? GetAccess(IType? parent)
        {
            if (parent is DescriptorProto message)
                return GetAccess(message);
            if (parent is EnumDescriptorProto @enum)
                return GetAccess(@enum);
            if (parent is FileDescriptorProto file)
                return GetAccess(file);
            return null;
        }
        /// <summary>
        /// Obtain the access of an item, accounting for the model's hierarchy
        /// </summary>
        protected Access GetAccess(FileDescriptorProto? obj)
            => NullIfInherit(obj?.Options?.GetOptions()?.Access) ?? Access.Public;

        /// <summary>
        /// Get the language version for this language from a schema
        /// </summary>
        protected virtual string? GetLanguageVersion(FileDescriptorProto obj) => null;

        private static Access? NullIfInherit(Access? access)
            => access == Access.Inherit ? null : access;
        /// <summary>
        /// Obtain the access of an item, accounting for the model's hierarchy
        /// </summary>
        protected Access GetAccess(DescriptorProto? obj)
            => NullIfInherit(obj?.Options?.GetOptions()?.Access)
            ?? NullIfInherit(GetAccess(obj?.Parent)) ?? Access.Public;
        /// <summary>
        /// Obtain the access of an item, accounting for the model's hierarchy
        /// </summary>
        protected Access GetAccess(FieldDescriptorProto? obj)
            => NullIfInherit(obj?.Options?.GetOptions()?.Access)
            ?? NullIfInherit(GetAccess(obj?.Parent as IType)) ?? Access.Public;
        /// <summary>
        /// Obtain the access of an item, accounting for the model's hierarchy
        /// </summary>
        protected Access GetAccess(EnumDescriptorProto? obj)
            => NullIfInherit(obj?.Options?.GetOptions()?.Access)
                ?? NullIfInherit(GetAccess(obj?.Parent)) ?? Access.Public;
        /// <summary>
        /// Obtain the access of an item, accounting for the model's hierarchy
        /// </summary>
        protected Access GetAccess(ServiceDescriptorProto obj)
            => NullIfInherit(obj?.Options?.GetOptions()?.Access) ?? Access.Public;
        /// <summary>
        /// Get the textual name of a given access level
        /// </summary>
        public virtual string GetAccess(Access access)
            => access.ToString();

        /// <summary>
        /// The indentation used by this code generator
        /// </summary>
        public virtual string Indent => "    ";
        /// <summary>
        /// The file extension of the files generatred by this generator
        /// </summary>
        protected abstract string DefaultFileExtension { get; }

        /// <summary>
        /// Should case-sensitivity be used when computing conflicts?
        /// </summary>
        protected internal virtual bool IsCaseSensitive => true;

        /// <summary>
        /// Handle keyword escaping in the language of this code generator
        /// </summary>
        /// <param name="identifier"></param>
        /// <returns></returns>
        protected abstract string Escape(string identifier);
        /// <summary>
        /// Execute the code generator against a FileDescriptorSet, yielding a sequence of files
        /// </summary>
        public override IEnumerable<CodeFile> Generate(FileDescriptorSet set, NameNormalizer? normalizer = null, Dictionary<string, string>? options = null)
        {
            foreach (var file in set.Files)
            {
                // a set loaded from a compiled descriptor never went through Process(), so the
                // editions feature resolution may not have run; it is cheap and idempotent
                file.ResolveFeatures();
            }
            foreach (var file in set.Files)
            {
                if (!file.IncludeInOutput) continue;

                var fileName = Path.ChangeExtension(file.Name, DefaultFileExtension);

                string generated;
                using (var buffer = new StringWriter())
                {
                    var ctx = new GeneratorContext(this, file, normalizer, buffer, Indent, options);

                    ctx.BuildTypeIndex(); // populates for TryFind<T>
                    WriteFile(ctx, file);
                    generated = buffer.ToString();
                }
                yield return new CodeFile(fileName, generated);
            }
        }

        static string GetNamespace(DescriptorProto message, string defaultNamespace)
        {
            var ns = message.Options?.GetOptions()?.Namespace;
            return ns.IsNullOrWhiteSpace() ? defaultNamespace : ns;
        }
        static string GetNamespace(EnumDescriptorProto @enum, string defaultNamespace)
        {
            var ns = @enum.Options?.GetOptions()?.Namespace;
            return ns.IsNullOrWhiteSpace() ? defaultNamespace : ns;
        }

        /// <summary>
        /// Emits the code for a file in a descriptor-set
        /// </summary>
        protected virtual void WriteFile(GeneratorContext ctx, FileDescriptorProto file)
        {
            object? state = null;
            WriteFileHeader(ctx, file, ref state);

            var @namespace = ctx.NameNormalizer.GetName(file) ?? "";

            if (!@namespace.IsNullOrWhiteSpace())
                WriteNamespaceHeader(ctx, @namespace);

            var messagesByNamespace = file.MessageTypes.ToLookup(x => GetNamespace(x, @namespace));
            var enumsByNamespace = file.EnumTypes.ToLookup(x => GetNamespace(x, @namespace));
            var namespaces = messagesByNamespace.Select(x => x.Key).Union(enumsByNamespace.Select(x => x.Key));

            void WriteMessagesAndEnums(string grp)
            {
                foreach (var inner in messagesByNamespace[grp])
                {
                    WriteMessage(ctx, inner);
                }
                foreach (var inner in enumsByNamespace[grp])
                {
                    WriteEnum(ctx, inner);
                }
            }

            WriteMessagesAndEnums(@namespace);

            foreach (var inner in file.Services)
            {
                WriteService(ctx, inner);
            }
            if (file.Extensions.Count != 0)
            {
                object? extState = null;
                WriteExtensionsHeader(ctx, file, ref extState);
                foreach (var ext in file.Extensions)
                {
                    WriteExtension(ctx, ext);
                }
                WriteExtensionsFooter(ctx, file, ref extState);
            }

            if (!@namespace.IsNullOrWhiteSpace())
                WriteNamespaceFooter(ctx, @namespace);


            foreach (var altNs in namespaces)
            {
                if (altNs == @namespace) continue;
                WriteNamespaceHeader(ctx, altNs);
                WriteMessagesAndEnums(altNs);
                WriteNamespaceFooter(ctx, altNs);
            }

            WriteFileFooter(ctx, file, ref state);
        }

        /// <summary>
        /// Opens the stated namespace
        /// </summary>
        protected abstract void WriteNamespaceHeader(GeneratorContext ctx, string @namespace);
        /// <summary>
        /// Closes the stated namespace
        /// </summary>
        protected abstract void WriteNamespaceFooter(GeneratorContext ctx, string @namespace);

        /// <summary>
        /// Emit code representing an extension field
        /// </summary>
        protected virtual void WriteExtension(GeneratorContext ctx, FieldDescriptorProto field) { }
        /// <summary>
        /// Emit code preceeding a set of extension fields
        /// </summary>
        protected virtual void WriteExtensionsHeader(GeneratorContext ctx, FileDescriptorProto file, ref object? state) { }
        /// <summary>
        /// Emit code following a set of extension fields
        /// </summary>
        protected virtual void WriteExtensionsFooter(GeneratorContext ctx, FileDescriptorProto file, ref object? state) { }
        /// <summary>
        /// Emit code preceeding a set of extension fields
        /// </summary>
        protected virtual void WriteExtensionsHeader(GeneratorContext ctx, DescriptorProto message, ref object? state) { }
        /// <summary>
        /// Emit code following a set of extension fields
        /// </summary>
        protected virtual void WriteExtensionsFooter(GeneratorContext ctx, DescriptorProto message, ref object? state) { }
        /// <summary>
        /// Emit code representing a service
        /// </summary>
        protected virtual void WriteService(GeneratorContext ctx, ServiceDescriptorProto service)
        {
            if (ctx.EmitServices)
            {
                object? state = null;
                WriteServiceHeader(ctx, service, ref state);
                foreach (var inner in service.Methods)
                {
                    WriteServiceMethod(ctx, inner, ref state);
                }
                WriteServiceFooter(ctx, service, ref state);
            }
        }
        /// <summary>
        /// Emit code following a set of service methods
        /// </summary>
        protected virtual void WriteServiceFooter(GeneratorContext ctx, ServiceDescriptorProto service, ref object? state) { }

        /// <summary>
        /// Emit code representing a service method
        /// </summary>
        protected virtual void WriteServiceMethod(GeneratorContext ctx, MethodDescriptorProto method, ref object? state) { }
        /// <summary>
        /// Emit code preceeding a set of service methods
        /// </summary>
        protected virtual void WriteServiceHeader(GeneratorContext ctx, ServiceDescriptorProto service, ref object? state) { }
        /// <summary>
        /// Check whether a particular message should be suppressed - for example because it represents a map
        /// </summary>
        protected virtual bool ShouldOmitMessage(GeneratorContext ctx, DescriptorProto message, ref object? state)
            => message.Options?.MapEntry ?? false; // don't write this type - use a dictionary instead

        /// <summary>
        /// Emit code representing a message type
        /// </summary>
        protected virtual void WriteMessage(GeneratorContext ctx, DescriptorProto message)
        {
            object? state = null;
            if (ShouldOmitMessage(ctx, message, ref state)) return;

            WriteMessageHeader(ctx, message, ref state);
            var oneOfs = OneOfStub.Build(message);

            if (WriteContructorHeader(ctx, message, ref state))
            {
                foreach (var inner in message.Fields)
                {
                    WriteInitField(ctx, inner, ref state, oneOfs);
                }
                WriteConstructorFooter(ctx, message, ref state);
            }
            foreach (var inner in message.Fields)
            {
                WriteField(ctx, inner, ref state, oneOfs);
            }

            if (oneOfs != null)
            {
                foreach (var stub in oneOfs)
                {
                    WriteOneOf(ctx, stub);
                }
            }

            foreach (var inner in message.NestedTypes)
            {
                WriteMessage(ctx, inner);
            }
            foreach (var inner in message.EnumTypes)
            {
                WriteEnum(ctx, inner);
            }
            if (message.Extensions.Count != 0)
            {
                object? extState = null;
                WriteExtensionsHeader(ctx, message, ref extState);
                foreach (var ext in message.Extensions)
                {
                    WriteExtension(ctx, ext);
                }
                WriteExtensionsFooter(ctx, message, ref extState);
            }
            WriteMessageFooter(ctx, message, ref state);
        }

        /// <summary>
        /// Emit code terminating a constructor, if one is required
        /// </summary>
        protected virtual void WriteConstructorFooter(GeneratorContext ctx, DescriptorProto message, ref object? state) { }

        /// <summary>
        /// Emit code initializing field values inside a constructor, if one is required
        /// </summary>
        protected virtual void WriteInitField(GeneratorContext ctx, FieldDescriptorProto field, ref object? state, OneOfStub[]? oneOfs) { }

        /// <summary>
        /// Emit code beginning a constructor, if one is required
        /// </summary>
        /// <returns>true if a constructor is required</returns>
        protected virtual bool WriteContructorHeader(GeneratorContext ctx, DescriptorProto message, ref object? state) => false;

        /// <summary>
        /// Emit code representing a message field
        /// </summary>
        protected abstract void WriteField(GeneratorContext ctx, FieldDescriptorProto field, ref object? state, OneOfStub[]? oneOfs);

        /// <summary>
        /// Indicates whether field presence tracking is suggested for this field
        /// </summary>
        protected bool TrackFieldPresence(GeneratorContext ctx, FieldDescriptorProto field, OneOfStub[]? oneOfs, out OneOfStub? oneOf)
        {
            // get the oneof, ignoring 'synthetic' oneofs from proto3-optional
            // (the CountTotal check would *also* work for this, but: let's be explicit and intentional)
            oneOf = (oneOfs is not null && field.ShouldSerializeOneofIndex() && !field.Proto3Optional) ? oneOfs[field.OneofIndex] : null;
            if (oneOf is not null && !ctx.OneOfEnums && oneOf.CountTotal == 1)
            {
                oneOf = null; // not really a one-of, then!
            }

            return field.label == FieldDescriptorProto.Label.LabelOptional // must be optional
                && oneOf is null // exclude "oneof" - tracked via the discriminator
                && field.type != FieldDescriptorProto.Type.TypeMessage // handled via obj-ref
                && field.type != FieldDescriptorProto.Type.TypeGroup // handled via obj-ref
                // explicit presence, from the resolved features; proto2, proto3-optional and
                // editions-default all land here, proto3-implicit and legacy-required do not
                && field.ResolvedFeatures.FieldPresence == FeatureSet.FieldPresence.Explicit;
        }

        /// <summary>
        /// Emit code following a set of message fields
        /// </summary>
        protected abstract void WriteMessageFooter(GeneratorContext ctx, DescriptorProto message, ref object? state);

        /// <summary>
        /// Emit code preceeding a set of message fields
        /// </summary>
        protected abstract void WriteMessageHeader(GeneratorContext ctx, DescriptorProto message, ref object? state);

        /// <summary>
        /// Emit code representing an enum type
        /// </summary>
        protected virtual void WriteEnum(GeneratorContext ctx, EnumDescriptorProto obj)
        {
            object? state = null;
            WriteEnumHeader(ctx, obj, ref state);
            foreach (var inner in obj.Values)
            {
                WriteEnumValue(ctx, inner, ref state);
            }
            WriteEnumFooter(ctx, obj, ref state);
        }

        /// <summary>
        /// Emit code representing 'oneof' elements as an enum discriminator
        /// </summary>
        protected virtual void WriteOneOf(GeneratorContext ctx, OneOfStub stub)
        {
            if (ctx.OneOfEnums && !stub.IsProto3OptionalSyntheticOneOf)
            {
                int index = stub.Index;
                var obj = stub.OneOf;
                object? state = null;
                WriteOneOfDiscriminator(ctx, obj, ref state);

                WriteOneOfEnumHeader(ctx, obj, ref state);
                foreach (var field in obj.Parent?.Fields ?? Enumerable.Empty<FieldDescriptorProto>())
                {
                    if (field.ShouldSerializeOneofIndex() && field.OneofIndex == index)
                    {
                        WriteOneOfEnumValue(ctx, field, ref state);
                    }
                }
                WriteOneOfEnumFooter(ctx, obj, ref state);
            }
        }

        /// <summary>
        /// Emit code preceeding a set of enum values
        /// </summary>
        protected abstract void WriteEnumHeader(GeneratorContext ctx, EnumDescriptorProto @enum, ref object? state);

        /// <summary>
        /// Emit code representing an enum value
        /// </summary>
        protected abstract void WriteEnumValue(GeneratorContext ctx, EnumValueDescriptorProto @enum, ref object? state);

        /// <summary>
        /// Emit code following a set of enum values
        /// </summary>
        protected abstract void WriteEnumFooter(GeneratorContext ctx, EnumDescriptorProto @enum, ref object? state);

        /// <summary>
        /// Emit code at the start of a file
        /// </summary>
        protected virtual void WriteFileHeader(GeneratorContext ctx, FileDescriptorProto file, ref object? state) { }

        /// <summary>
        /// Emit code at the end of a file
        /// </summary>
        protected virtual void WriteFileFooter(GeneratorContext ctx, FileDescriptorProto file, ref object? state) { }

        /// <summary>
        /// Emit the start of an enum declaration for 'oneof' groups, including the 0/None element
        /// </summary>
        protected virtual void WriteOneOfEnumHeader(GeneratorContext ctx, OneofDescriptorProto oneof, ref object? state) { }

        /// <summary>
        /// Emit a field-based entry for a 'oneof' groups's enum
        /// </summary>
        protected virtual void WriteOneOfEnumValue(GeneratorContext ctx, FieldDescriptorProto field, ref object? state) { }

        /// <summary>
        /// Emit the end of an enum declaration for 'oneof' groups
        /// </summary>
        protected virtual void WriteOneOfEnumFooter(GeneratorContext ctx, OneofDescriptorProto oneof, ref object? state) { }

        /// <summary>
        /// Emit  the discriminator accessor for 'oneof' groups
        /// </summary>
        protected virtual void WriteOneOfDiscriminator(GeneratorContext ctx, OneofDescriptorProto oneof, ref object? state) { }

        /// <summary>
        /// Convention-based suffix for 'oneof' enums
        /// </summary>
        protected const string OneOfEnumSuffixEnum = "OneofCase";

        /// <summary>
        /// Convention-based suffix for 'oneof' discriminators
        /// </summary>

        protected const string OneOfEnumSuffixDiscriminator = "Case";

        /// <summary>
        /// Indicates the kinds of service metadata that should be included
        /// </summary>
        [Flags]
        protected enum ServiceKinds
        {
            /// <summary>
            /// No serivices should be included
            /// </summary>
            None = 0,
            /// <summary>
            /// Indicates service metadata defined by WCF (System.ServiceModel) should be included
            /// </summary>
            Wcf = 1 << 0,
            /// <summary>
            /// Indicates service metadata defined by protobuf-net.Grpc should be included
            /// </summary>
            Grpc = 1 << 1,
        }

        /// <summary>
        /// Represents the state of a code-generation invocation
        /// </summary>
        protected class GeneratorContext
        {
            /// <summary>
            /// The file being processed
            /// </summary>
            public FileDescriptorProto File { get; }
            /// <summary>
            /// The token to use for indentation
            /// </summary>
            public string IndentToken { get; }
            /// <summary>
            /// The current indent level
            /// </summary>
            public int IndentLevel { get; private set; }
            /// <summary>
            /// The mechanism to use for name normalization
            /// </summary>
            public NameNormalizer NameNormalizer { get; }
            /// <summary>
            /// The output for this code generation
            /// </summary>
            public TextWriter Output { get; }
            /// <summary>
            /// The effective syntax of this code-generation cycle, defaulting to "proto2" if not explicity specified
            /// </summary>
            public string Syntax => File.Syntax.IsNullOrWhiteSpace() ? FileDescriptorProto.SyntaxProto2 : File.Syntax;

            /// <summary>
            /// Whether to emit enums and discriminators for oneof groups
            /// </summary>
            internal bool OneOfEnums { get; }

            /// <summary>
            /// Create a new GeneratorContext instance
            /// </summary>
            internal GeneratorContext(CommonCodeGenerator generator, FileDescriptorProto file, NameNormalizer? nameNormalizer, TextWriter output, string indentToken, Dictionary<string, string>? options)
            {
                if (nameNormalizer == null)
                {
                    string? nn = null;
                    if (options != null) options.TryGetValue("names", out nn);
                    // todo: support getting from a .proto extension?

                    if (nn != null) nn = nn.Trim();
                    if (string.Equals(nn, "auto", StringComparison.OrdinalIgnoreCase)) nameNormalizer = NameNormalizer.Default;
                    else if (string.Equals(nn, "original", StringComparison.OrdinalIgnoreCase)) nameNormalizer = NameNormalizer.Null;
                    else if (string.Equals(nn, "noplural", StringComparison.OrdinalIgnoreCase)) nameNormalizer = NameNormalizer.NoPlural;
                }

                string? langver = null;
                if (options != null) options.TryGetValue("langver", out langver); // explicit option first
                if (langver.IsNullOrWhiteSpace()) langver = generator.GetLanguageVersion(file); // then from file

                nameNormalizer ??= NameNormalizer.Default;
                nameNormalizer.IsCaseSensitive = generator.IsCaseSensitive;

                File = file;
                NameNormalizer = nameNormalizer;
                Output = output;
                IndentToken = indentToken;

                LanguageVersion = ParseVersion(langver);
                EmitRequiredDefaults = file.Options.GetOptions()?.EmitRequiredDefaults ?? false;
                _options = options;

                OneOfEnums = (File.Options?.GetOptions()?.EmitOneOfEnum ?? false) || (_options != null && _options.TryGetValue("oneof", out var oneof) && string.Equals(oneof, "enum", StringComparison.OrdinalIgnoreCase));

                EmitListSetters = IsEnabled("listset");

                EmitNullWrappers = IsEnabled("nullwrappers", true);
                // Three sources, strongest first (Marc, 2026-12-19): a person's explicit choice
                // ("nrt": protogen's +nrt, or NullableReferenceType on the AdditionalFiles item);
                // then the schema's (pb.csharp).nullable_reference_types, per file, message and
                // field, in either direction; then the default. The default is "nrtdefault", which
                // a build infers from the consuming compilation, and otherwise ON - which is what
                // the CLI and the website get, since annotations are what a modern consumer wants.
                if (GetCustomOption("nrt") is { } nrt && !nrt.IsNullOrWhiteSpace()) NullableReferenceTypesOverride = IsEnabledValue(nrt);
                EmitNullableReferenceTypes = NullableReferenceTypesFor(IsEnabled("nrtdefault", true), file.Options?.Features);
                NullableInScope = EmitNullableReferenceTypes;
                EmitCompatibilityLevelAttribute = IsEnabled("compatlevel", true);
                RepeatedAsList = IsEnabled("repeatedaslist");
                UnknownSubTypes = ParseUnknownSubTypes(GetCustomOption("subtypes"));
                PreserveUnknownFields = IsEnabled("preserveunknownfields", true);

                var s = GetCustomOption("services");
                void AddServices(string? value)
                {
                    value = value?.Trim();
                    if (value.IsNullOrWhiteSpace()) return;

                    if (!Enum.TryParse(value, true, out ServiceKinds parsed))
                    {   // for backwards-compatibility of what "services" meant in the past
                        parsed = IsEnabledValue(value) ? ServiceKinds.Wcf : ServiceKinds.None;
                    }
                    _serviceKinds |= parsed;
                }
                if (s is not null && s.IndexOf(';') >= 0)
                {
                    foreach (var part in s.Split(';'))
                    {
                        AddServices(part);
                    }
                }
                else
                {
                    AddServices(s);
                }
            }

            private ServiceKinds _serviceKinds;

            /// <summary>
            /// Whether repeated fields should be lists
            /// </summary>
            public bool RepeatedAsList { get; }

            /// <summary>
            /// Whether lists should be written with getters
            /// </summary>
            public bool EmitListSetters { get; }
            
            /// <summary>
            /// Whether wrappers.proto should be generated as C# nullable types (int?)
            /// </summary>
            public bool EmitNullWrappers { get; }

            /// <summary>
            /// Whether nullable reference type annotations should be emitted.
            /// </summary>
            /// <remarks>
            /// This is a request, not a decision: a generator whose language cannot express the
            /// annotations ignores it, and the C# generator additionally requires C# 8 - the
            /// <c>#nullable</c> directive is itself a C# 8 feature, so below that there is no way
            /// to say anything at all, not even "off".
            /// </remarks>
            public bool EmitNullableReferenceTypes { get; }

            /// <summary>The <c>nrt</c> option, where a person set it; it beats the schema.</summary>
            internal bool? NullableReferenceTypesOverride { get; }

            /// <summary>
            /// Whether a scope wants annotations: the explicit option if there is one, else what the
            /// scope's own features say, else whatever it inherits from <paramref name="enclosing"/>.
            /// </summary>
            internal bool NullableReferenceTypesFor(bool enclosing, FeatureSet? features)
                => NullableReferenceTypesOverride ?? CSharpFeatures.NullableReferenceTypesOf(features) ?? enclosing;

            /// <summary>
            /// The answer for whatever is being written right now - the file, then each message and
            /// field as the generator enters it; a generator that brackets scopes keeps this current.
            /// </summary>
            internal bool NullableInScope { get; set; }
            
            /// <summary>
            /// Whether well-known types should be marked with <see cref="CompatibilityLevel"/> instead of <see cref="DataFormat"/>
            /// </summary>
            public bool EmitCompatibilityLevelAttribute { get; }

            /// <summary>
            /// Whether generated types should preserve unknown fields (<c>IExtensible</c>); enabled by default; note
            /// that a message that declares extension ranges is always extensible, whatever this setting
            /// </summary>
            public bool PreserveUnknownFields { get; }

            /// <summary>
            /// Whether services should be emitted
            /// </summary>
            public bool EmitServices => _serviceKinds != ServiceKinds.None;


            /// <summary>
            /// What kinds of services should be emitted
            /// </summary>
            public bool EmitServicesFor(ServiceKinds anyOf)
                => (_serviceKinds & anyOf) != 0;

            /// <summary>
            /// Whether a custom option is enabled
            /// </summary>
            /// <summary>
            /// How generated messages should deal with the possibility of unknown sub-types.
            /// </summary>
            /// <remarks>
            /// A serializer must decide, per message written, whether the instance it was handed
            /// is really the type it was declared as - a derived instance would silently write
            /// the wrong shape. protobuf itself has no inheritance, so for generated DTOs the
            /// answer is always "it is", but nothing in the C# says so: a generated message is a
            /// <c>partial class</c>, which anyone may derive from. Hence a per-message runtime
            /// check that can never fire, unless the consumer says otherwise here.
            /// </remarks>
            public UnknownSubTypeHandling UnknownSubTypes { get; }

            private static UnknownSubTypeHandling ParseUnknownSubTypes(string? value)
            {
                value = value?.Trim();
                if (value.IsNullOrEmpty()) return UnknownSubTypeHandling.Default;
                if (string.Equals("sealed", value, StringComparison.OrdinalIgnoreCase))
                    return UnknownSubTypeHandling.Sealed;
                if (string.Equals("ignore", value, StringComparison.OrdinalIgnoreCase))
                    return UnknownSubTypeHandling.Ignore;
                // an unrecognised value is the shipped behaviour rather than an error: this is a
                // performance hint, and failing a build over a typo in one would be a poor trade
                return UnknownSubTypeHandling.Default;
            }

            internal bool IsEnabled(string key, bool defaultIfMissing = false)
                => IsEnabledValue(GetCustomOption(key), defaultIfMissing);

            internal bool IsEnabledValue(string? option, bool defaultIfMissing = false)
            {
                if (option.IsNullOrWhiteSpace()) return defaultIfMissing;
                option = option.Trim();
                if (option == "1") return true;
                if (string.Equals("yes", option, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals("true", option, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals("on", option, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            private readonly Dictionary<string, string>? _options;
            /// <summary>
            /// Gets the value of an OPTION/VALUE pair provided to the system
            /// </summary>
            public string? GetCustomOption(string key)
            {
                string? value = null;
                _options?.TryGetValue(key, out value);
                return value;
            }

            private static Version? ParseVersion(string? version)
            {
                if (version.IsNullOrWhiteSpace()) return null;
                version = version.Trim();

                if (Version.TryParse(version, out Version v)) return v;

                if (int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
                    return new Version(i, 0);

                return null;
            }

            /// <summary>
            /// Should default value initializers be emitted even for required values?
            /// </summary>
            internal bool EmitRequiredDefaults { get; set; }

            internal bool Supports(Version? version)
            {
                if (version == null) return true;
                var langver = LanguageVersion;
                if (langver == null) return true; // default is highest
                return langver >= version;
            }

            /// <summary>
            /// The specified language version (null if not specified)
            /// </summary>
            public Version? LanguageVersion { get; }

            /// <summary>
            /// Ends the current line
            /// </summary>
            public GeneratorContext WriteLine()
            {
                Output.WriteLine();
                return this;
            }
            /// <summary>
            /// Appends a value and ends the current line
            /// </summary>
            public GeneratorContext WriteLine(string line)
            {
                var indentLevel = IndentLevel;
                var target = Output;
                while (indentLevel-- > 0)
                {
                    target.Write(IndentToken);
                }
                target.WriteLine(line);
                return this;
            }
            /// <summary>
            /// Appends a value to the current line
            /// </summary>
            public TextWriter Write(string value)
            {
                var indentLevel = IndentLevel;
                var target = Output;
                while (indentLevel-- > 0)
                {
                    target.Write(IndentToken);
                }
                target.Write(value);
                return target;
            }
            /// <summary>
            /// Increases the indentation level
            /// </summary>
            public GeneratorContext Indent()
            {
                IndentLevel++;
                return this;
            }
            /// <summary>
            /// Decreases the indentation level
            /// </summary>
            public GeneratorContext Outdent()
            {
                IndentLevel--;
                return this;
            }

            /// <summary>
            /// Try to find a descriptor of the type specified by T with the given full name
            /// </summary>
            public T? TryFind<T>(string typeName) where T : class
            {
                if (!_knownTypes.TryGetValue(typeName, out var obj) || obj == null)
                {
                    return null;
                }
                return obj as T;
            }

            private readonly Dictionary<string, object> _knownTypes = new Dictionary<string, object>();

            internal void BuildTypeIndex()
            {
                void Index(string? fullyQualifiedName, object type)
                {
                    if (fullyQualifiedName is not null) _knownTypes[fullyQualifiedName] = type;
                }

                void AddMessage(DescriptorProto message)
                {
                    Index(message.FullyQualifiedName, message);
                    foreach (var @enum in message.EnumTypes)
                    {
                        Index(@enum.FullyQualifiedName, @enum);
                    }
                    foreach (var msg in message.NestedTypes)
                    {
                        AddMessage(msg);
                    }
                }
                {
                    var processedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var pendingFiles = new Queue<FileDescriptorProto>();

                    _knownTypes.Clear();
                    processedFiles.Add(File.Name);
                    pendingFiles.Enqueue(File);

                    while (pendingFiles.Count != 0)
                    {
                        var file = pendingFiles.Dequeue();

                        foreach (var @enum in file.EnumTypes)
                        {
                            Index(@enum.FullyQualifiedName, @enum);
                        }
                        foreach (var msg in file.MessageTypes)
                        {
                            AddMessage(msg);
                        }

                        if (file.HasImports())
                        {
                            foreach (var import in file.GetImports())
                            {
                                if (processedFiles.Add(import.Path))
                                {
                                    var importFile = file.Parent?.GetFile(file, import.Path);
                                    if (importFile != null) pendingFiles.Enqueue(importFile);
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}