# Kx

[![CI](https://github.com/NeuSharp/Kx/actions/workflows/ci.yml/badge.svg)](https://github.com/NeuSharp/Kx/actions/workflows/ci.yml)

Kx is a collection of independently versioned C# libraries from NeuSharp.
Each library has its own NuGet package, tests and release tags.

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

See [Contributing](CONTRIBUTING.md) for local package checks and [Releasing](docs/releasing.md)
for the per-package release process. Changes are recorded in [GitHub Releases](https://github.com/NeuSharp/Kx/releases).

[MIT license](LICENSE) · [Report a security issue](SECURITY.md)
