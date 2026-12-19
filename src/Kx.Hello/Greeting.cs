namespace Kx.Hello;

/// <summary>Creates English greetings.</summary>
public static class Greeting
{
    /// <summary>Greets the trimmed name, or returns <c>Hello, World!</c> for a missing or blank name.</summary>
    public static string SayHello(string? name = null) =>
        string.IsNullOrWhiteSpace(name) ? "Hello, World!" : $"Hello, {name.Trim()}!";
}
