# Kx.Hello

Create an English greeting from a name. The library targets .NET 11 and has no package dependencies.

```sh
dotnet package add Kx.Hello
```

```csharp
using Kx.Hello;

Console.WriteLine(Greeting.SayHello());              // Hello, World!
Console.WriteLine(Greeting.SayHello("  NeuSharp ")); // Hello, NeuSharp!
Console.WriteLine(Greeting.SayHello("小明"));        // Hello, 小明!
```

`SayHello` trims whitespace around the name and keeps spaces inside it.
Omitting the name or passing `null`, an empty string, or only whitespace produces `Hello, World!`.

[Source](https://github.com/NeuSharp/Kx/tree/main/src/Kx.Hello) · [MIT license](https://github.com/NeuSharp/Kx/blob/main/LICENSE)
