using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// The --wait example in the connect error must stay a generic placeholder.
/// A real profile name in shipped help text leaks an operator identifier to
/// every public clone (and to anyone reading a screenshot of the error).
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ConnectionCommandUnitTests
{
    [Fact]
    public void Invalid_wait_value_prints_a_generic_example_profile()
    {
        var command = new ConnectCommand(new ConnectionManager());

        CommandResult result = command.Execute(new[] { "example", "--wait", "invalid" });

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("connect my_profile --wait");
        result.Message.Should().NotContain("Lex_", "a real profile name must never ship in help text");
    }
}
