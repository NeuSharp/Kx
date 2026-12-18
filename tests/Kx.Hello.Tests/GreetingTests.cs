[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Kx.Hello.Tests;

[TestClass]
public sealed class GreetingTests
{
    [TestMethod]
    public void SayHelloWithoutArgumentsGreetsTheWorld()
    {
        Assert.AreEqual("Hello, World!", Greeting.SayHello());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\n")]
    public void SayHelloWithMissingNameGreetsTheWorld(string? name)
    {
        Assert.AreEqual("Hello, World!", Greeting.SayHello(name));
    }

    [TestMethod]
    [DataRow("NeuSharp", "Hello, NeuSharp!")]
    [DataRow("  Ada Lovelace\t", "Hello, Ada Lovelace!")]
    [DataRow("小明", "Hello, 小明!")]
    public void SayHelloGreetsTheRecipient(string name, string expected)
    {
        Assert.AreEqual(expected, Greeting.SayHello(name));
    }
}
