using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ProtoBuf.Reflection.Test
{
    public class OneOfEnumCodeGenTests
    {
        // proto3 `optional` fields are represented by synthetic oneofs in the descriptor
        const string OptionalFieldsSchema = @"
syntax = ""proto3"";
message Order {
  int32 quantity = 1;
  optional int32 discount = 2;
  optional string note = 3;
}";

        const string MixedSchema = @"
syntax = ""proto3"";
message ExampleMessage {
  oneof ExampleMessageOneOf {
    TypeOne TypeOne = 1;
    TypeTwo TypeTwo = 2;
  }
  optional int32 extra = 3;
}
message TypeOne { double numericValue = 1; }
message TypeTwo { double numericValue = 1; }";

        private static string Generate(string schema, CodeGenerator generator = null)
        {
            var set = new FileDescriptorSet();
            Assert.True(set.Add("test.proto", source: new StringReader(schema)));
            set.Process();
            Assert.Empty(set.GetErrors().Where(x => x.IsError));
            var options = new Dictionary<string, string>
            {
                { "oneof", "enum" },
            };
            return (generator ?? CSharpCodeGenerator.Default).Generate(set, options: options).Single().Text;
        }

        [Fact]
        public void CSharpOneOfEnumIgnoresProto3OptionalSyntheticOneOfs()
        {
            var code = Generate(OptionalFieldsSchema);

            // the optional fields are tracked via presence fields, not oneof unions
            Assert.Contains("private int? __pbn__Discount;", code);
            Assert.Contains("private string? __pbn__Note;", code); // v4 annotates generated C# by default

            // ...so no discriminator / enum should reference the synthetic oneofs
            Assert.DoesNotContain("__pbn___discount", code);
            Assert.DoesNotContain("__pbn___note", code);
            Assert.DoesNotContain("DiscountOneofCase", code);
            Assert.DoesNotContain("NoteOneofCase", code);
        }

        [Fact]
        public void CSharpOneOfEnumKeepsRealOneOfAlongsideOptionalFields()
        {
            var code = Generate(MixedSchema);

            // the real oneof still gets its discriminator, union field, and enum
            Assert.Contains("private global::ProtoBuf.DiscriminatedUnionObject __pbn__ExampleMessageOneOf;", code);
            Assert.Contains("public ExampleMessageOneOfOneofCase ExampleMessageOneOfCase => (ExampleMessageOneOfOneofCase)__pbn__ExampleMessageOneOf.Discriminator;", code);
            Assert.Contains("public enum ExampleMessageOneOfOneofCase", code);

            // the optional field stays on presence tracking, with no synthetic oneof output
            Assert.Contains("private int? __pbn__Extra;", code);
            Assert.DoesNotContain("__pbn___extra", code);
            Assert.DoesNotContain("ExtraOneofCase", code);
        }

        [Fact]
        public void VisualBasicOneOfEnumIgnoresProto3OptionalSyntheticOneOfs()
        {
            var code = Generate(OptionalFieldsSchema, VBCodeGenerator.Default);

            Assert.DoesNotContain("__pbn___discount", code);
            Assert.DoesNotContain("__pbn___note", code);
            Assert.DoesNotContain("DiscountOneofCase", code);
            Assert.DoesNotContain("NoteOneofCase", code);
        }
    }
}
