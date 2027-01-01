using IdmClone.Core.Bridge;
using IdmClone.Core.Models;

namespace IdmClone.Core.Tests;

public class PowerActionRunnerTests
{
    [Theory]
    [InlineData(CompletionPowerAction.Shutdown, false, "/s /t 0")]
    [InlineData(CompletionPowerAction.Shutdown, true, "/s /f /t 0")]
    [InlineData(CompletionPowerAction.Restart, false, "/r /t 0")]
    [InlineData(CompletionPowerAction.Restart, true, "/r /f /t 0")]
    [InlineData(CompletionPowerAction.Sleep, false, null)]
    [InlineData(CompletionPowerAction.Hibernate, true, null)]
    [InlineData(CompletionPowerAction.Lock, false, null)]
    [InlineData(CompletionPowerAction.None, false, null)]
    public void BuildShutdownArguments_ReturnsExpectedFlags(CompletionPowerAction action, bool force, string? expected)
    {
        Assert.Equal(expected, PowerActionRunner.BuildShutdownArguments(action, force));
    }

    [Theory]
    [InlineData("Sleep", CompletionPowerAction.Sleep)]
    [InlineData("shutdown", CompletionPowerAction.Shutdown)]
    [InlineData("  hibernate ", CompletionPowerAction.Hibernate)]
    [InlineData("invalid", CompletionPowerAction.None)]
    [InlineData(null, CompletionPowerAction.None)]
    public void Parse_ResolvesCaseInsensitiveOrDefaultsToNone(string? input, CompletionPowerAction expected)
    {
        Assert.Equal(expected, PowerActionRunner.Parse(input));
    }

    [Theory]
    [InlineData(CompletionPowerAction.None, false, "NOOP")]
    [InlineData(CompletionPowerAction.ExitApp, false, "NOOP")]
    [InlineData(CompletionPowerAction.Sleep, false, "DRY_RUN:Sleep:force=False")]
    [InlineData(CompletionPowerAction.Hibernate, true, "DRY_RUN:Hibernate:force=True")]
    [InlineData(CompletionPowerAction.Shutdown, true, "DRY_RUN:Shutdown:force=True")]
    [InlineData(CompletionPowerAction.Restart, false, "DRY_RUN:Restart:force=False")]
    [InlineData(CompletionPowerAction.Lock, false, "DRY_RUN:Lock:force=False")]
    public void Execute_DryRun_NeverTriggersOsPower(CompletionPowerAction action, bool force, string expected)
    {
        Assert.Equal(expected, PowerActionRunner.Execute(action, force, dryRun: true));
    }
}