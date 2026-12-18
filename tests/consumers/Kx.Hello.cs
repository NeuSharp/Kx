using Kx.Hello;

if (Greeting.SayHello() != "Hello, World!" || Greeting.SayHello("  小明 ") != "Hello, 小明!")
{
    throw new InvalidOperationException("Unexpected greeting from the installed package.");
}

Console.WriteLine(Greeting.SayHello("NeuSharp"));
