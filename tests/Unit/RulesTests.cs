using ReconcileLab.Domain;
using Xunit;

namespace ReconcileLab.Tests;

public sealed class RulesTests
{
    [Theory]
    [InlineData("submitting", "uncertain", true)]
    [InlineData("uncertain", "accepted", true)]
    [InlineData("accepted", "uncertain", false)]
    [InlineData("rejected", "submitting", false)]
    [InlineData("created", "accepted", false)]
    [InlineData("uncertain", "manual_review", true)]
    public void StateMachineProtectsTerminalResults(string from, string to, bool valid) => Assert.Equal(valid, OperationRules.CanTransition(from, to));

    [Theory]
    [InlineData(1, 50, 1)]
    [InlineData(12500, 10, 11250)]
    [InlineData(99, 100, 0)]
    public void MonetaryRoundingIsDecimalHalfUp(long minor, int discount, long expected) => Assert.Equal(expected, OperationRules.DiscountedMinor(minor, discount));

    [Theory]
    [InlineData(0, "GTQ", "demo")]
    [InlineData(-1, "USD", "demo")]
    [InlineData(100, "EUR", "demo")]
    [InlineData(100, "GTQ", " ")]
    public void InvalidMoneyAndReferenceAreRejected(long amount, string currency, string reference) => Assert.Throws<ArgumentException>(() => OperationRules.Validate(amount, currency, reference));

    [Fact]
    public void PayloadHashIncludesScenarioAndMoney()
    {
        var hash = OperationRules.Hash(10, "GTQ", "demo", "accept");
        Assert.Equal(hash, OperationRules.Hash(10, "GTQ", "demo", "accept"));
        Assert.NotEqual(hash, OperationRules.Hash(11, "GTQ", "demo", "accept"));
        Assert.NotEqual(hash, OperationRules.Hash(10, "GTQ", "demo", "reject"));
    }
}
