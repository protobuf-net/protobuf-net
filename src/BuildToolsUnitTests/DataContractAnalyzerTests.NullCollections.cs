using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ProtoBuf.BuildTools.Analyzers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests
{
    // PBN0028: an empty collection is normally not written at all, so on read the member keeps
    // whatever construction left there - and for a non-nullable collection that nothing initializes,
    // that is a null the compiler believes cannot happen. Every "reported" shape below was probed
    // against RuntimeTypeModel and comes back null from an empty collection; every "not reported"
    // one either comes back empty or has promised nothing.
    public partial class ProtobufFieldAnalyzerTests
    {
        // positional records need the init-only marker, which the netstandard reference set lacks
        private const string IsExternalInit = @"
namespace System.Runtime.CompilerServices
{
    public class IsExternalInit {}
}";

        private async Task<List<Diagnostic>> NullCollectionDiagnosticsAsync(string source)
            => (await AnalyzeAsync(source)).Where(x => x.Descriptor == DataContractAnalyzer.NonNullableCollectionLeftNull).ToList();

        // the shape that motivated the rule: an empty array is not written, and SkipConstructor means
        // the primary constructor never runs to assign it - so `new TestRecord([])` comes back null
        [Fact]
        public async Task ReportsPositionalRecordUnderSkipConstructor()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
[ProtoContract(SkipConstructor = true)]
public record TestRecord([property: ProtoMember(1)] string[] Array);
" + IsExternalInit);

            var diag = Assert.Single(diags);
            Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
            var message = diag.GetMessage(CultureInfo.InvariantCulture);
            Assert.StartsWith("'Array' is a non-nullable collection, but SkipConstructor means no constructor or initializer runs on deserialize;", message);
            // a positional record's property is init-only, so a callback cannot assign it and is not offered
            Assert.EndsWith("To fix: declare it nullable, or mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format).", message);

            Assert.Equal("Array", diag.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diag.Location.SourceSpan));
        }

        [Theory]
        // an initializer is compiled into the constructor, so it does not run either
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = new();")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; } = new();")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; init; } = new();")]
        [InlineData("[ProtoMember(1)] public int[] Items = new int[0];")]
        [InlineData("[ProtoMember(1)] public Dictionary<int, string> Items { get; set; } = new();")]
        [InlineData("[ProtoMember(1)] public IList<int> Items { get; set; } = new List<int>();")]
        [InlineData("[ProtoMember(1)] public HashSet<string> Items { get; set; } = new();")]
        [InlineData("[ProtoMember(1, IsPacked = true)] public int[] Items { get; set; } = new int[0];")]
        // nor does the constructor
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } public Foo() { Items = new(); }")]
        // not part of the contract at all: nothing ever assigns it
        [InlineData("public List<int> Items { get; set; } = new();")]
        [InlineData("private readonly Dictionary<int, int> Items = new();")]
        [InlineData("[ProtoIgnore] public List<int> Items { get; set; } = new();")]
        // a callback that assigns something else does not count
        [InlineData(@"[ProtoMember(1)] public List<int> Items { get; set; } = new();
                      public int Other { get; set; }
                      [ProtoAfterDeserialization] public void After() => Other = 1;")]
        public async Task ReportsUnderSkipConstructor(string body)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true)]
public class Foo {{
    {body}
}}
" + IsExternalInit);

            var diag = Assert.Single(diags);
            Assert.StartsWith("'Items' is a non-nullable collection, but SkipConstructor means", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // a struct contract is read into `default` and never constructed, SkipConstructor or not -
        // so neither its initializers nor its explicit parameterless constructor run (probed)
        [Theory]
        [InlineData("[ProtoContract]", "[ProtoMember(1)] public List<int> Items = new(); public Foo() { }")]
        [InlineData("[ProtoContract]", "[ProtoMember(1)] public List<int> Items; public Foo() { Items = new(); }")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; set; }")]
        public async Task ReportsOnStructContract(string contract, string body)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
{contract}
public struct Foo {{
    {body}
}}");

            var diag = Assert.Single(diags);
            Assert.StartsWith("'Items' is a non-nullable collection, but a struct contract is never constructed on deserialize", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // only the hierarchy root's callbacks are invoked (TypeSerializer checks IsRootType), so a
        // sub-type's own callback restores nothing at run time and must not silence the warning
        [Theory]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "= new();")]
        [InlineData("[ProtoContract]", "= null!;")]
        public async Task ReportsWhenOnlyASubTypeCallbackRestores(string contract, string initializer)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(Derived))]
public class Base {{ }}
{contract}
public class Derived : Base {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }} {initializer}
    [ProtoAfterDeserialization] public void After() => Items ??= new();
}}");

            var diag = Assert.Single(diags);
            Assert.Contains("'Items'", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // a list-like type that opts out of list handling is an ordinary message, so SkipConstructor
        // applies to it like any other contract
        [Fact]
        public async Task ReportsOnListLikeContractThatIgnoresListHandling()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true, IgnoreListHandling = true)]
public class Foo : List<int> {
    [ProtoMember(1)] public List<string> Tags { get; } = new();
}");

            var diag = Assert.Single(diags);
            Assert.StartsWith("'Tags' is a non-nullable collection, but SkipConstructor means", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // a contract base that does not [ProtoInclude] the type leaves it a root of its own, and a
        // root's callbacks run (probed) - PBN0013 is what reports the missing include
        [Fact]
        public async Task DoesNotReportWhenAnUnincludedSubTypeCallbackRestores()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Base { }
[ProtoContract(SkipConstructor = true)]
public class Derived : Base {
    [ProtoMember(1)] public List<int> Items { get; set; } = new();
    [ProtoAfterDeserialization] public void After() => Items ??= new();
}");

            Assert.Empty(diags);
        }

        // ...but overriding a virtual callback the root declares does run, since the root's method
        // is invoked virtually
        [Fact]
        public async Task DoesNotReportWhenASubTypeOverridesTheRootCallback()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(Derived))]
public class Base {
    [ProtoAfterDeserialization] public virtual void After() { }
}
[ProtoContract(SkipConstructor = true)]
public class Derived : Base {
    [ProtoMember(1)] public List<int> Items { get; set; } = new();
    public override void After() => Items ??= new();
}");

            Assert.Empty(diags);
        }

        [Theory]
        // no initializer at all: CS8618 says so too, but CS8618 is routinely switched off in DTO projects
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; }")]
        // ...and these are the routine ways of silencing it, none of which assign anything
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = null!;")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = default!;")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = default(List<int>)!;")]
        [InlineData("[ProtoMember(1)] public string[] Items = null!;")]
        [InlineData("[ProtoMember(1)] public required List<int> Items { get; set; }")]
        // protobuf-net calls the parameterless constructor, not the one that assigns it
        [InlineData(@"[ProtoMember(1)] public List<int> Items { get; set; }
                      private Foo() { }
                      public Foo(List<int> items) { Items = items; }")]
        public async Task ReportsWhenNothingInitializes(string body)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Foo {{
    {body}
}}");

            var diag = Assert.Single(diags);
            Assert.Equal(
                "'Items' is a non-nullable collection, but nothing assigns it when protobuf-net constructs the instance; it is null whenever the payload does not carry it, and an empty collection is normally not written at all. To fix: declare it nullable, initialize it, or mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format).",
                diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // the message suggests only what works: an initializer needs a constructor that runs,
        // null-wrapping needs a member that is written, and with no constructor a callback is left
        [Theory]
        [InlineData("[ProtoContract, System.Runtime.Serialization.DataContract]", "[System.Runtime.Serialization.DataMember(Order = 1)] public List<int> Items { get; set; } = null!;",
            "declare it nullable, or initialize it")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();",
            "declare it nullable, mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format), or restore it in a deserialization callback")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "public List<int> Items { get; set; } = new();",
            "declare it nullable, or restore it in a deserialization callback")]
        // ...and a callback only where it may assign the member: not getter-only, init-only or readonly
        [InlineData("[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; } = new();",
            "declare it nullable, or mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format)")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; init; } = new();",
            "declare it nullable, or mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format)")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "private readonly List<int> Items = new();",
            "declare it nullable")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; private set; } = new();",
            "declare it nullable, mark it [NullWrappedCollection] so that an empty one is written (this changes the wire format), or restore it in a deserialization callback")]
        public async Task SuggestsOnlyFixesThatWork(string contract, string body, string fixes)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
{contract}
public class Foo {{
    {body}
}}");

            var diag = Assert.Single(diags);
            Assert.EndsWith(" To fix: " + fixes + ".", diag.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(!contract.Contains("SkipConstructor") ? "true" : "false", diag.Properties["Constructed"]);
            Assert.Equal(body.Contains("ProtoMember") ? "true" : "false", diag.Properties["HasProtoMember"]);
        }

        // an abstract base is constructed as part of the concrete type, which runs its constructor
        // as usual - so the question is only whether anything in it assigns the member
        [Fact]
        public async Task ReportsOnAbstractBaseWhenNothingInitializes()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(Derived))]
public abstract class Base {
    [ProtoMember(1)] public List<int> Items { get; set; } = null!;
}
[ProtoContract]
public class Derived : Base { }");

            var diag = Assert.Single(diags);
            Assert.Contains("'Items'", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        private const string LazyOverride = "private List<int>? _items; public override List<int> Items { get => _items ??= new(); set => _items = value; }";

        private Task<List<Diagnostic>> HierarchyDiagnosticsAsync(string baseKind, string subTypes, string include = "ProtoInclude(10, typeof(D))")
            => NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
[ProtoContract, {include}]
public {baseKind} B {{
    [ProtoMember(1)] public virtual List<int> Items {{ get; set; }} = null!;
    [MemberNotNull(nameof(Items))] protected void Init() => Items = new();
    [ProtoAfterDeserialization] public virtual void After() {{ }}
}}
{subTypes}");

        // an abstract type is only ever read as one of its sub-types, so it is enough that each of
        // their constructors assigns the member (probed)
        [Theory]
        [InlineData("[ProtoContract] public class D : B { public D() { Items = new(); } }")]
        [InlineData("[ProtoContract] public class D : B { private D() { this.Items = new(); } }")]
        [InlineData("[ProtoContract] public class D : B { public D() { base.Items = new(); } }")]
        [InlineData("[ProtoContract] public class D : B { public D() { Init(); } }")]
        // one its parameterless constructor chains to counts as well
        [InlineData("[ProtoContract] public class D : B { public D() : this(1) { } public D(int x) { Items = new(); } }")]
        // or makes up for it otherwise: in its override of the root's callback, or of the property
        [InlineData("[ProtoContract] public class D : B { public override void After() => Items ??= new(); }")]
        [InlineData("[ProtoContract] public class D : B { public override List<int> Items { get; set; } = new(); }")]
        [InlineData("[ProtoContract] public class D : B { private List<int>? _items; public override List<int> Items { get => _items ??= new(); set => _items = value; } }")]
        // every one of them
        [InlineData(@"[ProtoContract] public class D : B { public D() { Items = new(); } }
                      [ProtoContract] public class E : B { public E() { Items = new(); } }", "ProtoInclude(10, typeof(D)), ProtoInclude(11, typeof(E))")]
        // by way of what lies between: an abstract type in the middle is constructed by its sub-type
        [InlineData(@"[ProtoContract, ProtoInclude(10, typeof(E))] public abstract class D : B { }
                      [ProtoContract] public class E : D { public E() { Items = new(); } }")]
        [InlineData(@"[ProtoContract, ProtoInclude(10, typeof(E))] public abstract class D : B { protected D() { } protected D(int x) { Items = new(); } }
                      [ProtoContract] public class E : D { public E() : base(1) { } }")]
        // no answer for a sub-type is no answer for the base: with no constructor to call, it cannot be
        // deserialized (PBN0015)
        [InlineData("[ProtoContract] public class D : B { public D(int x) { } }")]
        // ...even where another sub-type plainly leaves it alone
        [InlineData(@"[ProtoContract] public class D : B { public D(int x) { } }
                      [ProtoContract] public class E : B { }", "ProtoInclude(10, typeof(D)), ProtoInclude(11, typeof(E))")]
        // nor is there one with no sub-type in sight: linked by name, or not linked here at all
        [InlineData("[ProtoContract] public class D : B { public D() { Items = new(); } }", "ProtoInclude(10, \"D\")")]
        [InlineData("", "ProtoReserved(5)")]
        public async Task DoesNotReportAbstractBaseWhenEverySubTypeInitializes(string subTypes, string include = "ProtoInclude(10, typeof(D))")
        {
            Assert.Empty(await HierarchyDiagnosticsAsync("abstract class", subTypes, include));
        }

        // ...and one that leaves it alone is read with a null, whatever the others do (probed)
        [Theory]
        [InlineData("abstract class", "sub-type 'E'", @"[ProtoContract] public class D : B { public D() { Items = new(); } }
                      [ProtoContract] public class E : B { }", "ProtoInclude(10, typeof(D)), ProtoInclude(11, typeof(E))")]
        [InlineData("abstract class", "sub-type 'D'", @"[ProtoContract, ProtoInclude(10, typeof(E))] public class D : B { }
                      [ProtoContract] public class E : D { public E() { Items = new(); } }")]
        // protobuf-net calls the parameterless one, whatever that chains to
        [InlineData("abstract class", "sub-type 'D'", "[ProtoContract] public class D : B { public D() { } public D(List<int> items) { Items = items; } }")]
        [InlineData("abstract class", "sub-type 'D'", "[ProtoContract] public class D : B { public D() : this(1) { } public D(int x) { } }")]
        // the assignment is to another instance
        [InlineData("abstract class", "sub-type 'D'", "[ProtoContract] public class D : B { public static D? Last; public D() { if (Last is null) Last = new D { Items = new() }; } }")]
        // a property that only hides it, and a callback of its own, which never runs
        [InlineData("abstract class", "sub-type 'D'", "[ProtoContract] public class D : B { public new List<int> Items { get; set; } = new(); }")]
        [InlineData("abstract class", "sub-type 'D'", "[ProtoContract] public class D : B { [ProtoAfterDeserialization] public void Mine() => Items ??= new(); }")]
        // a base that is not abstract can be read as itself, and then no sub-type's constructor runs
        [InlineData("class", "instance", "[ProtoContract] public class D : B { public D() { Items = new(); } }")]
        public async Task ReportsBaseWhenSomeConcreteTypeLeavesItNull(string baseKind, string constructs, string subTypes, string include = "ProtoInclude(10, typeof(D))")
        {
            var diag = Assert.Single(await HierarchyDiagnosticsAsync(baseKind, subTypes, include));
            Assert.StartsWith($"'Items' is a non-nullable collection, but nothing assigns it when protobuf-net constructs the {constructs};", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // an abstract type is constructed through whichever constructor the concrete type picks, so an
        // assignment in any of them counts, and the sub-type need not assign it again
        [Theory]
        [InlineData("protected B(List<int> items) { Items = items; }")]
        [InlineData("protected B() { } protected B(List<int> items) { Items = items; }")]
        public async Task DoesNotReportAbstractBaseThatAssignsInAnyConstructor(string constructors)
        {
            Assert.Empty(await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }}
    {constructors}
}}
[ProtoContract] public class D : B {{ public D() : base(new List<int>()) {{ }} }}"));
        }

        // an override has storage of its own: what the base's was initialized to is beside the point, and
        // it is the override that is reported, once, where it can be fixed (probed)
        [Theory]
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = new();", "public override List<int> Items { get; set; } = null!;", true)]
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = null!;", "public override List<int> Items { get; set; } = null!;", true)]
        [InlineData("[ProtoMember(1)] public abstract List<int> Items { get; set; }", "public override List<int> Items { get; set; } = null!;", true)]
        [InlineData("[ProtoMember(1)] public abstract List<int> Items { get; set; }", "public override List<int> Items { get; set; } = new();", false)]
        [InlineData("[ProtoMember(1)] public abstract List<int> Items { get; set; }", "public override List<int> Items { get; set; } public D() { Items = new(); }", false)]
        // the base assigns through the override
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } protected B() { Items = new(); }", "public override List<int> Items { get; set; } = null!;", false)]
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = null!; [ProtoAfterDeserialization] public void After() => Items ??= new();", "public override List<int> Items { get; set; } = null!;", false)]
        // written as the base's attributes say
        [InlineData("[ProtoMember(1), NullWrappedCollection] public virtual List<int> Items { get; set; } = new();", "public override List<int> Items { get; set; } = null!;", false)]
        [InlineData("public virtual List<int> Items { get; set; } = new();", "public override List<int> Items { get; set; } = null!;", false)]
        // not linked, so the base's members are not written for it - which is PBN0013's
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = new();", "public override List<int> Items { get; set; } = null!;", false, "ProtoReserved(5)")]
        // SkipConstructor leaves it null whatever its initializer, and the base's callback still runs
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = new();", "public override List<int> Items { get; set; } = new();", true, "ProtoInclude(10, typeof(D))", "(SkipConstructor = true)")]
        [InlineData("[ProtoMember(1)] public virtual List<int> Items { get; set; } = new(); [ProtoAfterDeserialization] public void After() => Items ??= new();", "public override List<int> Items { get; set; } = new();", false, "ProtoInclude(10, typeof(D))", "(SkipConstructor = true)")]
        public async Task ReportsAnOverrideWhereItIsDeclared(string baseBody, string body, bool reported, string include = "ProtoInclude(10, typeof(D))", string options = "")
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, {include}] public abstract class B {{ {baseBody} }}
[ProtoContract{options}] public class D : B {{
    {body}
}}");

            if (!reported)
            {
                Assert.Empty(diags);
                return;
            }
            var diag = Assert.Single(diags);
            Assert.Equal("D", diag.Location.SourceTree!.GetRoot(TestContext.Current.CancellationToken).FindNode(diag.Location.SourceSpan)
                .FirstAncestorOrSelf<ClassDeclarationSyntax>()!.Identifier.ValueText);
            Assert.StartsWith("'Items' is a non-nullable collection, but " + (options.Length == 0 ? "nothing assigns it when protobuf-net constructs the instance;" : "SkipConstructor means no constructor or initializer runs on deserialize;"),
                diag.GetMessage(CultureInfo.InvariantCulture));
            // [NullWrappedCollection] would have to go on the base's, which is what is written, and a `?`
            // on both
            Assert.Equal("false", diag.Properties["HasProtoMember"]);
            Assert.Contains("To fix: declare it nullable, as well as the property it overrides, or ", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // ...and anything else that shares its name with a member of the base is another member, which
        // the base does not assign (probed)
        [Theory]
        [InlineData("[ProtoMember(1)] private List<int> _items; protected B() { _items = new(); }", "[ProtoMember(1)] private List<int> _items = null!;", "")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } protected B() { Items = new(); }", "[ProtoMember(1)] public new List<string> Items { get; set; } = null!;", "")]
        [InlineData("[ProtoMember(1)] private List<int> _items = new(); [ProtoAfterDeserialization] public void After() => _items ??= new();", "[ProtoMember(1)] private List<int> _items = new();", "(SkipConstructor = true)")]
        public async Task ReportsAMemberThatSharesItsNameWithOneOfTheBase(string baseBody, string body, string options)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D))] public class B {{ {baseBody} }}
[ProtoContract{options}] public class D : B {{
    {body}
}}");

            // under SkipConstructor the base's callback does restore the base's own
            var diag = Assert.Single(diags);
            Assert.Equal("D", (await diag.Location.SourceTree!.GetRootAsync(TestContext.Current.CancellationToken)).FindNode(diag.Location.SourceSpan)
                .FirstAncestorOrSelf<ClassDeclarationSyntax>()!.Identifier.ValueText);
        }

        // the attribute of a partial callback is on one part, or either, and its body in the other (probed)
        [Theory]
        [InlineData("[ProtoAfterDeserialization] partial void OnAfter();", "partial void OnAfter() { Items ??= new(); }", 0)]
        [InlineData("partial void OnAfter();", "[ProtoAfterDeserialization] partial void OnAfter() { Items ??= new(); }", 0)]
        [InlineData("[ProtoAfterDeserialization] partial void OnAfter();", "partial void OnAfter() { }", 1)]
        public async Task ReadsTheBodyOfAPartialCallback(string defining, string implementing, int expected)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true)]
public partial class Foo {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }} = new();
    {defining}
}}
public partial class Foo {{ {implementing} }}");

            Assert.Equal(expected, diags.Count);
        }

        // a null array is a legal argument, if a pointless one, and must not take the analyzer down
        [Fact]
        public async Task ToleratesMemberNotNullOfNothing()
        {
            Assert.Single(await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
[ProtoContract]
public class Foo {
    [ProtoMember(1)] public List<int> Items { get; set; } = null!;
    public Foo() => Init();
    [MemberNotNull((string[])null!)] private void Init() { }
}"));
        }

        // a parameterless constructor that chains to another is as good as the one it reaches; which one
        // that is is not followed, so an assignment in any of them counts (probed)
        [Theory]
        [InlineData("public Foo() : this(1) { } public Foo(int x) { }", 1)]
        [InlineData("public Foo() : this(1) { } public Foo(int x) : this(\"\") { } public Foo(string x) { Items = new(); }", 0)]
        [InlineData("public Foo() : this(1) { Items = new(); } public Foo(int x) { }", 0)]
        public async Task FollowsAChainedConstructor(string constructors, int expected)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Foo {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }} = null!;
    {constructors}
}}");

            Assert.Equal(expected, diags.Count);
        }

        // `= null!` in the constructor is no more an assignment than on the member, and it comes after any
        // initializer, or a constructor it chains to (probed)
        [Theory]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } public Foo() { Items = null!; }")]
        // there for the serializer, beside the one everyone else calls
        [InlineData("[ProtoMember(1)] public List<int> Items { get; private set; } private Foo() => this.Items = default!; public Foo(List<int> items) { Items = items; }")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = new(); public Foo() { Items = ((List<int>)null!); }")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } public static List<int>? Last; public Foo() { Items = Last = null; }")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } = new(); public static List<int>? Last; public Foo() { Last = Items = null!; }")]
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } public Foo() : this(1) { Items = null!; } public Foo(int x) { Items = new(); }")]
        // a return of its own is all that a lambda has
        [InlineData("[ProtoMember(1)] public List<int> Items { get; set; } public System.Func<int> One; public Foo() { One = () => { return 1; }; Items = null!; }")]
        public async Task ReportsWhatTheConstructorSetsToNull(string body)
        {
            var diag = Assert.Single(await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Foo {{
    {body}
}}"));
            Assert.StartsWith("'Items' is a non-nullable collection, but the constructor that protobuf-net calls sets it to null;", diag.GetMessage(CultureInfo.InvariantCulture));
            Assert.Contains("To fix: declare it nullable, initialize it there instead, or mark it", diag.GetMessage(CultureInfo.InvariantCulture));
            // which would silence nothing
            Assert.Equal("false", diag.Properties["Constructed"]);
        }

        // ...provided that it is what the constructor leaves there, and the constructor that does it
        [Theory]
        [InlineData("", "public Foo() { Items = null!; Items = new(); }")]
        [InlineData("", "public Foo() { Items = null!; Init(); } [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Items))] private void Init() => Items = new();")]
        [InlineData("", "public Foo() { Items = null!; } [ProtoAfterDeserialization] public void After() => Items ??= new();")]
        [InlineData("", "public Foo() { Init(); void Init() { Items = new(); } }")]
        [InlineData(" = new();", "public Foo() { if (Lazy) Items = null!; } public static bool Lazy;")]
        [InlineData(" = new();", "public Foo() { if (Lazy) return; Items = null!; } public static bool Lazy;")]
        [InlineData(" = new();", "public Foo() { Reset = () => Items = null!; } public System.Action Reset;")]
        [InlineData(" = new();", "public Foo() { Items ??= null!; }")]
        [InlineData(" = new();", "public Foo() { } public Foo(int x) { Items = null!; }")]
        [InlineData(" = new();", "public void Clear() { Items = null!; }")]
        [InlineData(" = new();", "public void Clear() { Items = null!; }", "()")]
        // a setter runs whatever it is given, and this one promises the member: the compiler accepts it too
        [InlineData("", "public Foo() { Mode = default; } private int _mode; public int Mode { get => _mode; [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Items))] set { _mode = value; Items = new(); } }")]
        [InlineData("", "public Foo() { Name = null; } private string? _name; public string? Name { get => _name; [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Items))] set { _name = value; Items ??= new(); } }")]
        public async Task DoesNotReportWhatTheConstructorDoesNotLeaveNull(string initializer, string body, string primary = "")
        {
            Assert.Empty(await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Foo{primary} {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }}{initializer}
    {body}
}}"));
        }

        // a constructor with no body at all has nothing to read, and must not take the analyzer down
        [Fact]
        public async Task ToleratesAnExternConstructor()
            => Assert.DoesNotContain(await AnalyzeAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class Foo {
    [ProtoMember(1)] public List<int> Items { get; set; } = new();
    public extern Foo();
}"), x => x.Id == "AD0001");

        // an abstract type's constructor is not the last to run, and a callback restores nothing with a null
        [Theory]
        [InlineData("[ProtoContract] public class D : B { public D() { Items = new(); } }", null)]
        [InlineData("[ProtoContract] public class D : B { public D() { Items = null!; } }", "nothing assigns it when protobuf-net constructs the sub-type 'D'")]
        [InlineData("[ProtoContract(SkipConstructor = true)] public class D : B { public override void After() { Items = null!; } }", "SkipConstructor on the sub-type 'D' means")]
        public async Task ReportsAbstractBaseWhereASubTypeAssignsOnlyNull(string derived, string? reason)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }}
    protected B() {{ Items = null!; }}
    [ProtoAfterDeserialization] public virtual void After() {{ }}
}}
{derived}");
            if (reason is null) Assert.Empty(diags);
            else Assert.Contains(reason, Assert.Single(diags).GetMessage(CultureInfo.InvariantCulture));
        }

        // the sub-type of a generic base derives from a construction of it
        [Theory]
        [InlineData("Items = new();", 0)]
        [InlineData("", 1)]
        public async Task ReportsGenericAbstractBaseByItsSubTypes(string constructor, int expected)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B<T> {{
    [ProtoMember(1)] public List<T> Items {{ get; set; }} = null!;
}}
[ProtoContract] public class D : B<int> {{ public D() {{ {constructor} }} }}");

            Assert.Equal(expected, diags.Count);
        }

        // ...and that construction's own override is the base's, not one that a sub-type makes of it
        [Fact]
        public async Task ReportsOverrideOnGenericAbstractBase()
        {
            var diag = Assert.Single(await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(B<int>))]
public abstract class A { [ProtoMember(1)] public abstract List<int> Items { get; set; } }
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B<T> : A { public override List<int> Items { get; set; } = null!; }
[ProtoContract] public class D : B<int> { }"));
            Assert.Contains("constructs the sub-type 'D'", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // only the root's callbacks run, so one first declared further down restores nothing, whoever
        // overrides it (probed)
        [Fact]
        public async Task ReportsWhenTheOverriddenCallbackIsNotTheRoots()
        {
            var diag = Assert.Single(await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(B))] public abstract class A { }
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B : A {
    [ProtoMember(1)] public List<int> Items { get; set; } = null!;
    [ProtoAfterDeserialization] public virtual void After() { }
}
[ProtoContract] public class D : B { public override void After() => Items ??= new(); }"));
            Assert.Contains("constructs the sub-type 'D'", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // an override is usually in a file of its own, and means the same there
        [Theory]
        [InlineData("null!", 1)]
        [InlineData("default!", 1)]
        [InlineData("new()", 0)]
        public async Task ReadsAnOverrideInAnotherFile(string initializer, int expected)
        {
            var diagnostics = await AnalyzeMultiFileAsync(new List<string>
            {
@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D))]
public abstract class B
{
    [ProtoMember(1)] public virtual List<int> Items { get; set; } = null!;
}",
$@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public class D : B
{{
    public override List<int> Items {{ get; set; }} = {initializer};
}}",
            });

            Assert.Equal(expected, diagnostics.Count(x => x.Descriptor == DataContractAnalyzer.NonNullableCollectionLeftNull));
        }

        // SkipConstructor belongs to the concrete type being read, so a sub-type that sets it leaves
        // the members it inherits unconstructed as well, whatever the base says (probed)
        [Theory]
        [InlineData("[ProtoContract]", "class")]
        // an abstract base's own SkipConstructor is inert; the sub-type's is not
        [InlineData("[ProtoContract(SkipConstructor = true)]", "abstract class")]
        public async Task ReportsBaseMemberWhenASubTypeSkipsConstructor(string contract, string kind)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
{contract}
[ProtoInclude(10, typeof(Derived))]
public {kind} Base {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }} = new();
}}
[ProtoContract(SkipConstructor = true)]
public class Derived : Base {{ }}");

            var diag = Assert.Single(diags);
            Assert.StartsWith("'Items' is a non-nullable collection, but SkipConstructor on the sub-type 'Derived' means no constructor or initializer runs when one is deserialized;", diag.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal("false", diag.Properties["Constructed"]);
        }

        // ...unless the sub-type makes up for it, by overriding the callback its root declares, or the
        // property itself with a getter that does not hand out the null (probed)
        [Theory]
        [InlineData(LazyOverride, LazyOverride, null)]
        [InlineData(LazyOverride, "", "E")]
        [InlineData("public override void After() => Items ??= new();", "public override void After() => Items ??= new();", null)]
        [InlineData("public override void After() => Items ??= new();", "", "E")]
        [InlineData("", "public override void After() => Items ??= new();", "D")]
        public async Task ReportsOnlySubTypesThatSkipConstructorAndLeaveItNull(string first, string second, string? reported)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(D)), ProtoInclude(11, typeof(E))]
public class B {{
    [ProtoMember(1)] public virtual List<int> Items {{ get; set; }} = new();
    [ProtoAfterDeserialization] public virtual void After() {{ }}
}}
[ProtoContract(SkipConstructor = true)] public class D : B {{ {first} }}
[ProtoContract(SkipConstructor = true)] public class E : B {{ {second} }}");

            if (reported is null) Assert.Empty(diags);
            else Assert.Contains($"SkipConstructor on the sub-type '{reported}' means", Assert.Single(diags).GetMessage(CultureInfo.InvariantCulture));
        }

        // ...at any depth, and whichever level sets it, so long as that level is concrete (probed)
        [Theory]
        [InlineData("[ProtoContract]", "class", "[ProtoContract(SkipConstructor = true)]", "Leaf")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "class", "[ProtoContract]", "Middle")]
        [InlineData("[ProtoContract(SkipConstructor = true)]", "abstract class", "[ProtoContract(SkipConstructor = true)]", "Leaf")]
        public async Task ReportsBaseMemberWhenADeeperSubTypeSkipsConstructor(string middleContract, string middleKind, string leafContract, string skipping)
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(Middle))]
public class Base {{
    [ProtoMember(1)] public List<int> Items {{ get; set; }} = new();
}}
{middleContract}
[ProtoInclude(10, typeof(Leaf))]
public {middleKind} Middle : Base {{ }}
{leafContract}
public class Leaf : Middle {{ }}");

            var diag = Assert.Single(diags);
            Assert.Contains($"but SkipConstructor on the sub-type '{skipping}' means", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // the mirror image: SkipConstructor on the abstract base alone is inert, since the concrete
        // sub-type runs the base constructor as usual - and so the initializer (probed)
        [Fact]
        public async Task DoesNotReportWhenOnlyAnAbstractBaseSkipsConstructor()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true), ProtoInclude(10, typeof(Derived))]
public abstract class Base {
    [ProtoMember(1)] public List<int> Items { get; set; } = new();
}
[ProtoContract]
public class Derived : Base { }");

            Assert.Empty(diags);
        }

        [Theory]
        // declared nullable: the compiler already makes every reader deal with null
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int>? Items { get; set; }")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int>? Items { get; set; }")]
        // oblivious: nothing was promised
        [InlineData("", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();")]
        [InlineData("#nullable disable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; }")]
        // not a collection, or not one that can be null
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public string Name { get; set; } = \"\";")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public byte[] Data { get; set; } = new byte[0];")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public System.Collections.Immutable.ImmutableArray<int> Items { get; set; }")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "public static List<int> Items { get; } = new();")]
        // initialized by construction
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; } = new List<int>();")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } = [];")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public int[] Items = System.Array.Empty<int>();")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } public Foo() { Items = new(); }")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } public Foo() { this.Items = new(); }")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } public Foo() : this(new List<int>()) { } public Foo(List<int> items) { Items = items; }")]
        // restored by a deserialization callback, which runs on either path
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", @"[ProtoMember(1)] public List<int> Items { get; set; } = new();
                      [ProtoAfterDeserialization] public void After() => Items ??= new();")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", @"[ProtoMember(1)] public List<int> Items { get; set; } = new();
                      [ProtoBeforeDeserialization] public void Before() { Items = new(); }")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", @"[ProtoMember(1)] public List<int> Items { get; set; } = new();
                      [System.Runtime.Serialization.OnDeserialized] public void After(System.Runtime.Serialization.StreamingContext ctx) => this.Items ??= new();")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", @"[ProtoMember(1)] public List<int> Items { get; set; } = new();
                      [System.Runtime.Serialization.OnDeserializing] public void Before(System.Runtime.Serialization.StreamingContext ctx) => Items = new();")]
        [InlineData("#nullable enable", "[ProtoContract]", @"[ProtoMember(1)] public List<int> Items { get; set; } = null!;
                      [ProtoAfterDeserialization] public void After() => Items ??= new();")]
        // SkipConstructor on an abstract type is inert: the concrete type's own setting decides
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();", "abstract class")]
        // a surrogate is what gets constructed, never this type
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true, Surrogate = typeof(FooSurrogate))]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();")]
        // with no parameterless constructor there is nothing to deserialize into - PBN0015's error
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<int> Items { get; set; } public Foo(int x) { Items = null!; }")]
        // the compiler accepts an `out` argument as assigning it, and a `ref` one is there to be assigned
        [InlineData("#nullable enable", "[ProtoContract]", @"[ProtoMember(1)] public List<int> Items;
                      public Foo() { Make(out Items); } private static void Make(out List<int> items) => items = new();")]
        [InlineData("#nullable enable", "[ProtoContract]", @"[ProtoMember(1)] public List<int> Items;
                      public Foo() { Ensure(ref Items!); } private static void Ensure(ref List<int>? items) => items ??= new();")]
        // constructed as usual and never written: whatever the constructor left, deserialized or not
        [InlineData("#nullable enable", "[ProtoContract]", "public List<int> Cache { get; set; } = null!;")]
        // a hand-written serializer does its own constructing
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true, Serializer = typeof(FooSerializer))]", "[ProtoMember(1)] public List<int> Items { get; set; } = new();")]
        // null-wrapping writes the wrapper even for an empty collection, which then comes back empty
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1), NullWrappedCollection] public List<int> Items { get; set; } = new();")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1), NullWrappedCollection] public Dictionary<int, string> Items { get; set; } = null!;")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1), NullWrappedCollection(AsGroup = true)] public int[] Items = null!;")]
        // an enumerable message is written even when empty, so it is no collection here
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "[ProtoMember(1)] public PathMessage Path { get; set; } = new();")]
        // a type protobuf-net treats as a collection is serialized as one, and its members are
        // never read at all (probed) - SkipConstructor or not
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", "public List<string> Tags { get; } = new();", "class", " : List<int>")]
        [InlineData("#nullable enable", "[ProtoContract]", "[ProtoMember(1)] public List<string> Tags { get; set; } = null!;", "class", " : List<int>")]
        // assignments the compiler itself accepts as initializing: a [MemberNotNull] helper or
        // setter, and a tuple deconstruction
        [InlineData("#nullable enable", "[ProtoContract]", @"[ProtoMember(1)] public List<int> Items { get; set; }
                      public Foo() { Init(); }
                      [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Items))] private void Init() => Items = new();")]
        [InlineData("#nullable enable", "[ProtoContract]", @"private List<int> _items;
                      [ProtoMember(1)] public List<int> Items { get => _items; [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_items))] set => _items = value; }
                      public Foo() { Items = new(); }")]
        [InlineData("#nullable enable", "[ProtoContract]", @"[ProtoMember(1)] public List<int> Items { get; set; }
                      [ProtoMember(2)] public List<int> Others { get; set; }
                      public Foo() { (Items, Others) = (new(), new()); }")]
        [InlineData("#nullable enable", "[ProtoContract(SkipConstructor = true)]", @"[ProtoMember(1)] public List<int> Items { get; set; }
                      [ProtoAfterDeserialization] public void After() => Restore();
                      [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Items))] private void Restore() => Items ??= new();")]
        public async Task DoesNotReport(string nullable, string contract, string body, string kind = "class", string bases = "")
        {
            var diags = await NullCollectionDiagnosticsAsync($@"
{nullable}
using ProtoBuf;
using System.Collections.Generic;
{contract}
public {kind} Foo{bases} {{
    {body}
}}
[ProtoContract]
public class FooSurrogate {{
    public static implicit operator Foo?(FooSurrogate? value) => null;
    public static implicit operator FooSurrogate?(Foo? value) => null;
}}
public class FooSerializer {{ }}
[ProtoContract(IgnoreListHandling = true)]
public class PathMessage : IEnumerable<int> {{
    public IEnumerator<int> GetEnumerator() => throw null!;
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw null!;
}}");

            Assert.Empty(diags);
        }

        // the motivating record, fixed by null-wrapping: the wrapper is written for an empty array
        [Fact]
        public async Task DoesNotReportNullWrappedPositionalRecord()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
[ProtoContract(SkipConstructor = true)]
public record TestRecord([property: ProtoMember(1), NullWrappedCollection] string[] Array);
" + IsExternalInit);

            Assert.Empty(diags);
        }

        // a positional record without SkipConstructor needs a parameterless constructor, and C# makes
        // that chain to the primary one - which assigns its parameters, and nothing else (probed)
        [Fact]
        public async Task ReportsOnlyWhatAPositionalRecordDoesNotAssign()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract]
public record Foo([property: ProtoMember(1)] List<int> Items)
{
    public Foo() : this(new List<int>()) { }
    [ProtoMember(2)] public List<int> Tags { get; set; } = null!;
}
" + IsExternalInit);

            Assert.StartsWith("'Tags'", Assert.Single(diags).GetMessage(CultureInfo.InvariantCulture));
        }

        // ...and an abstract one is constructed through whichever constructor the derived type picks
        [Fact]
        public async Task DoesNotReportAbstractPositionalRecord()
        {
            var diags = await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract, ProtoInclude(10, typeof(Derived))]
public abstract record Base([property: ProtoMember(1)] List<int> Items);
[ProtoContract]
public record Derived() : Base(new List<int>());
" + IsExternalInit);

            Assert.Empty(diags);
        }

        private Task<List<Diagnostic>> MemberDiagnosticsAsync(string contract, string member)
            => NullCollectionDiagnosticsAsync($@"
#nullable enable
using ProtoBuf;
using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Xml.Serialization;
{contract}
public class Foo {{
    {member}
}}");

        // a [DataMember] is only read on a [DataContract], and an [XmlElement] or [XmlArray] on an
        // [XmlType] - and only with an Order to be its field number, unless that is inferred; anything
        // else is never written, so what is left in it is not protobuf-net's doing (probed)
        [Theory]
        [InlineData(true, "[ProtoContract, DataContract]", "[DataMember(Order = 1)]")]
        [InlineData(true, "[ProtoContract(InferTagFromName = true), DataContract]", "[DataMember]")]
        [InlineData(true, "[ProtoContract]", "[field: ProtoMember(1)]")]
        [InlineData(false, "[ProtoContract]", "[DataMember(Order = 1)]")]
        [InlineData(false, "[ProtoContract, XmlType]", "[DataMember(Order = 1)]")]
        [InlineData(true, "[ProtoContract, XmlType]", "[XmlElement(Order = 1)]")]
        [InlineData(true, "[ProtoContract, XmlType]", "[XmlArray(Order = 1)]")]
        [InlineData(true, "[ProtoContract(InferTagFromName = true), XmlType]", "[XmlElement]")]
        [InlineData(true, "[ProtoContract, XmlType, DataContract]", "[DataMember(Order = 1), XmlIgnore]")]
        [InlineData(false, "[ProtoContract]", "[XmlElement(Order = 1)]")]
        [InlineData(false, "[ProtoContract, DataContract]", "[XmlElement(Order = 1)]")]
        [InlineData(false, "[ProtoContract, XmlType]", "[XmlElement]")]
        [InlineData(false, "[ProtoContract, XmlType]", "[XmlElement(Order = 0)]")]
        [InlineData(false, "[ProtoContract, XmlType]", "[XmlElement(Order = 1), XmlIgnore]")]
        [InlineData(false, "[ProtoContract(UseProtoMembersOnly = true), XmlType]", "[XmlElement(Order = 1)]")]
        [InlineData(false, "[ProtoContract, DataContract]", "[DataMember]")]
        [InlineData(false, "[ProtoContract, DataContract]", "[DataMember(Order = 0)]")]
        [InlineData(false, "[ProtoContract, DataContract]", "[DataMember(Order = 1), ProtoIgnore]")]
        [InlineData(false, "[ProtoContract(UseProtoMembersOnly = true), DataContract]", "[DataMember(Order = 1)]")]
        public async Task ReportsOnlyWhereTheAttributesAreRead(bool reported, string contract, string attributes)
        {
            var diags = await MemberDiagnosticsAsync(contract, attributes + " public List<int> Items { get; set; } = null!;");
            Assert.Equal(reported ? 1 : 0, diags.Count);
        }

        // ImplicitFields writes members that carry no attribute at all: with AllPublic a public field
        // or a property with a public getter, with AllFields any field, backing fields included (probed)
        [Theory]
        [InlineData("AllPublic", "public List<int> Items { get; set; } = null!;")]
        [InlineData("AllPublic", "public List<int> Items { get; private set; } = null!;")]
        [InlineData("AllPublic", "public List<int> Items = null!;")]
        [InlineData("AllPublic", "[ProtoMember(1)] private List<int> Items = null!;")]
        [InlineData("AllFields", "private List<int> Items = null!;")]
        [InlineData("AllFields", "private List<int> Items { get; set; } = null!;")]
        // the field behind the property is what is written, and it carries no [ProtoIgnore]
        [InlineData("AllFields", "[ProtoIgnore] public List<int> Items { get; set; } = null!;")]
        public async Task ReportsImplicitFieldsMember(string mode, string member)
        {
            var diag = Assert.Single(await MemberDiagnosticsAsync($"[ProtoContract(ImplicitFields = ImplicitFields.{mode})]", member));
            Assert.StartsWith("'Items' is a non-nullable collection, but nothing assigns it", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // ...and nothing else, so a private cache on an AllPublic contract is the compiler's business.
        // [DataMember] does not bring it back: an implicit mode honours only protobuf-net's attributes
        [Theory]
        [InlineData("AllPublic", "private List<int> _cache = null!;")]
        [InlineData("AllPublic", "internal List<int> Cache { get; set; } = null!;")]
        [InlineData("AllPublic", "public List<int> Cache { private get; set; } = null!;")]
        [InlineData("AllPublic", "[DataMember(Order = 1)] private List<int> _cache = null!;")]
        [InlineData("AllPublic", "[ProtoIgnore] public List<int> Cache { get; set; } = null!;")]
        [InlineData("AllPublic", "[NonSerialized] public List<int> Cache = null!;")]
        [InlineData("AllFields", "[ProtoIgnore] private List<int> _cache = null!;")]
        [InlineData("AllFields", "[NonSerialized] private List<int> _cache = null!;")]
        [InlineData("AllFields", "[field: NonSerialized] public List<int> Cache { get; set; } = null!;")]
        [InlineData("AllFields", "[field: ProtoIgnore] public List<int> Cache { get; set; } = null!;")]
        public async Task DoesNotReportMemberThatImplicitFieldsLeavesOut(string mode, string member)
        {
            Assert.Empty(await MemberDiagnosticsAsync($"[ProtoContract(ImplicitFields = ImplicitFields.{mode})]", member));
        }

        // only an IEnumerable<T> is a collection to protobuf-net: a contract implementing just the
        // non-generic IEnumerable is an ordinary message, whose members are read as usual (probed)
        [Fact]
        public async Task ReportsOnContractThatIsOnlyNonGenericEnumerable()
        {
            var diag = Assert.Single(await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true)]
public class Foo : System.Collections.IEnumerable {
    [ProtoMember(1)] public List<int> Items { get; set; } = new();
    public System.Collections.IEnumerator GetEnumerator() => null!;
}"));
            Assert.StartsWith("'Items' is a non-nullable collection, but SkipConstructor means", diag.GetMessage(CultureInfo.InvariantCulture));
        }

        // a partial type is visited once per declaration, and each member must be reported once
        [Fact]
        public async Task ReportsOncePerMemberAcrossPartialDeclarationsInOneFile()
        {
            var diags = (await NullCollectionDiagnosticsAsync(@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true)]
public partial class Foo
{
    [ProtoMember(1)] public List<int> First { get; set; } = new();
}
public partial class Foo
{
    public List<int> Second { get; set; } = new();
}")).Select(x => x.GetMessage(CultureInfo.InvariantCulture)).OrderBy(x => x).ToList();

            Assert.Equal(2, diags.Count);
            Assert.StartsWith("'First'", diags[0]);
            Assert.StartsWith("'Second'", diags[1]);
        }

        [Fact]
        public async Task ReportsOncePerMemberAcrossPartialDeclarations()
        {
            var diagnostics = await AnalyzeMultiFileAsync(new List<string>
            {
@"
#nullable enable
using ProtoBuf;
using System.Collections.Generic;
[ProtoContract(SkipConstructor = true)]
public partial class Foo
{
    [ProtoMember(1)] public List<int> First { get; set; } = new();
}",
@"
#nullable enable
using System.Collections.Generic;
public partial class Foo
{
    public List<int> Second { get; set; } = new();
}",
            });

            var diags = diagnostics.Where(x => x.Descriptor == DataContractAnalyzer.NonNullableCollectionLeftNull)
                .Select(x => x.GetMessage(CultureInfo.InvariantCulture)).OrderBy(x => x).ToList();
            Assert.Equal(2, diags.Count);
            Assert.StartsWith("'First'", diags[0]);
            Assert.StartsWith("'Second'", diags[1]);
        }
    }
}
