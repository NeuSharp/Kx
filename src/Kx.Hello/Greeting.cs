namespace Kx.Hello;

/// <summary>Creates English greetings.</summary>
public static class Greeting
{
    /// <summary>Greets a person by name or says "Hello, World!".</summary>
    /// <param name="name">The recipient's name. Surrounding whitespace is ignored.</param>
    /// <returns>A greeting addressed to the recipient, or to World if the name is null or blank.</returns>
    public static string SayHello(string? name = null) =>
        string.IsNullOrWhiteSpace(name) ? "Hello, World!" : $"Hello, {name.Trim()}!";
}
