# Kx

[![CI](https://github.com/NeuSharp/Kx/actions/workflows/ci.yml/badge.svg)](https://github.com/NeuSharp/Kx/actions/workflows/ci.yml)

NeuSharp publishes each Kx library as an independently versioned NuGet package.

| Package | What it does | Tag format |
| --- | --- | --- |
| [Kx.Hello](src/Kx.Hello) | Creates a greeting with an optional name. | `hello/vMAJOR.MINOR.PATCH` |

## Try Kx.Hello

From a .NET 11 console project, run `dotnet package add Kx.Hello`.

```csharp
using Kx.Hello;

Console.WriteLine(Greeting.SayHello("NeuSharp")); // Hello, NeuSharp!
```

## Build from source

Install the [SDK](https://dotnet.microsoft.com/download/dotnet/11.0) pinned in
[global.json](global.json). All projects target .NET 11 with C# 15.

```sh
dotnet restore Kx.slnx --locked-mode
dotnet format Kx.slnx --verify-no-changes --no-restore
dotnet build Kx.slnx -c Release --no-restore
dotnet test --solution Kx.slnx -c Release --no-build --minimum-expected-tests 1
```

[Contributing](CONTRIBUTING.md) · [Releases](https://github.com/NeuSharp/Kx/releases) · [MIT license](LICENSE) · [Report a security issue](SECURITY.md)
