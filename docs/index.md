protobuf-net
-

# What is protobuf-net?

protobuf-net is a .NET library that implements the Protocol Buffers wire format, providing high performance binary reliable cross-platform serialization. It primarily targets a "code first" approach, which contrasts to the schema-first approach more common to Protocol Buffers,
but which makes it really easy to work with idiomatic .NET types, including pre-existing types. protobuf-net now also integrates with [protobuf-net.Grpc](https://grpc.protobuf-net.dev/), to offer a code-first gRPC experience similar to WCF.

## Getting started

[Getting started](https://docs.protobuf-net.dev/getting_started) - install, declare a contract, serialize and
deserialize, and work with collections (including streaming large numbers of items).

## Release Notes

[Change history and pending changes are here](https://docs.protobuf-net.dev/releasenotes)

## Other topics

- [Attributes reference](https://docs.protobuf-net.dev/attributes) - the contract attributes, and what their options do
- [Configuring types without attributes, using `RuntimeTypeModel`](https://docs.protobuf-net.dev/runtime_type_model)
- [Handling `null` values/collections](https://docs.protobuf-net.dev/nullwrappers)
- [`CompatibilityLevel`](https://docs.protobuf-net.dev/compatibilitylevel)
- [Code-first gRPC, with protobuf-net.Grpc](https://grpc.protobuf-net.dev/) ([getting started](https://grpc.protobuf-net.dev/gettingstarted))
- [Build Tools for protobuf-net and protobuf-net.Grpc](https://docs.protobuf-net.dev/build_tools)
- [Compile-time serializers, for native AOT and trimming](https://docs.protobuf-net.dev/aot)
- [Generating code from .proto files at build-time](https://docs.protobuf-net.dev/contract_first)
- [protogen: schema options, and generating code programmatically](https://docs.protobuf-net.dev/protogen)
- [Editions](https://docs.protobuf-net.dev/editions)
- [Delimited encoding (groups), and why it is usually faster to write](https://docs.protobuf-net.dev/delimited)
- [Schema analysis tools](https://docs.protobuf-net.dev/schemas)
- [protobuf-net.dev](https://protobuf-net.dev/) - generate code from a `.proto` schema, or decode a raw protobuf payload, in your browser
- [Memory use and message size limits](https://docs.protobuf-net.dev/memory_and_size_limits)
- [Using protobuf-net with Noda Time](https://docs.protobuf-net.dev/nodatime)

## Donate

protobuf-net is maintained purely out of my own time - it is not sponsored on an ongoing basis, but if you want to contribute towards the ongoing support, options include:

- [![Buy Me A Coffee](https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png)](https://www.buymeacoffee.com/marcgravell)
- [GitHub Sponsors](https://github.com/sponsors/mgravell)
- something else in mind? please contact me!
