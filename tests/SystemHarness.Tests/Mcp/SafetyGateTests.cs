using System.Text.Json;
using SystemHarness.Mcp;
using SystemHarness.Mcp.Dispatch;
using SystemHarness.Mcp.Tools;

namespace SystemHarness.Tests.Mcp;

/// <summary>
/// Drives <see cref="DispatchTools"/> end to end: a refused command must never reach its handler,
/// an allowed one must. Each check is exercised in both directions.
/// </summary>
// ActionLog is process-wide (refusals are recorded there), so this class shares its collection.
[Collection("StaticState")]
[Trait("Category", "CI")]
public class SafetyGateTests : IDisposable
{
    private static readonly WindowInfo Notepad = Window(1, "Notepad", new Rectangle(100, 100, 400, 300));
    private static readonly WindowInfo Browser = Window(2, "Browser", new Rectangle(600, 100, 400, 300));

    private readonly EmergencyStop _stop = new();
    private readonly RateLimiter _rate = new();
    private readonly SafeZone _zone = new();
    private readonly FakeWindows _windows = new([Notepad, Browser]) { Foreground = Notepad };
    private readonly CommandRegistry _registry = new();
    private readonly Dictionary<string, int> _calls = [];
    private readonly DispatchTools _dispatch;

    public SafetyGateTests()
    {
        _dispatch = new DispatchTools(_registry, new SafetyGate(_stop, _rate, _zone, _windows), _stop);
        Register("mouse.click", "mouse");
        Register("keyboard.type", "keyboard");
        Register("window.close", "window");
        Register("vision.click_text", "vision");
        Register("file.write", "file");
        Register("file.move", "file");
        Register("safety.resume", "safety");
        Register("window.list", "window", mutation: false);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        _stop.Dispose();
    }

    // --- Operator rules ---

    private DispatchTools Ruled(string? deny = null, string? requireApproval = null) =>
        new(_registry, new SafetyGate(_stop, _rate, _zone, _windows, new OperatorRules(deny, requireApproval)), _stop);

    private static string RequestFile(string response)
    {
        var message = JsonElement.Parse(response).GetRawText().Replace("\\u0027", "'", StringComparison.Ordinal);
        var id = System.Text.RegularExpressions.Regex.Match(message, "with id '([0-9a-f]{8})'").Groups[1].Value;
        return ConfirmationManager.Check(id).FilePath;
    }

    private static void Answer(string response, string status)
    {
        var file = RequestFile(response);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"pending\"", $"\"{status}\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("file")]
    [InlineData("file.write")]
    [InlineData("mouse, FILE.write")]
    public async Task Deny_RefusesTheCategoryOrTheCommand(string deny)
    {
        var dispatch = Ruled(deny);

        AssertRefused(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken), "denied_by_operator");
        AssertOk(await dispatch.DoAsync("window.close", """{"titleOrHandle":"Notepad"}""", TestContext.Current.CancellationToken));
        Assert.Equal(0, Calls("file.write"));
    }

    [Fact]
    public async Task Deny_HoldsBackAReadToo_ButNeverTheSafetyCommands()
    {
        var dispatch = Ruled(deny: "window,safety");

        AssertRefused(await dispatch.GetAsync("window.list", null, TestContext.Current.CancellationToken), "denied_by_operator");
        AssertOk(await dispatch.DoAsync("safety.resume", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RequireApproval_RunsTheApprovedCallOnce()
    {
        var dispatch = Ruled(requireApproval: "file.write");
        const string Args = """{"path":"a.txt"}""";

        var asked = await dispatch.DoAsync("file.write", Args, TestContext.Current.CancellationToken);
        AssertRefused(asked, "approval_required");
        AssertRefused(await dispatch.DoAsync("file.write", Args, TestContext.Current.CancellationToken), "approval_required");
        Assert.Equal(0, Calls("file.write"));

        Answer(asked, "approved");

        // Another call is not the approved one
        AssertRefused(await dispatch.DoAsync("file.write", """{"path":"b.txt"}""", TestContext.Current.CancellationToken), "approval_required");
        AssertOk(await dispatch.DoAsync("file.write", Args, TestContext.Current.CancellationToken));
        AssertRefused(await dispatch.DoAsync("file.write", Args, TestContext.Current.CancellationToken), "approval_required");
        Assert.Equal(1, Calls("file.write"));
    }

    [Fact]
    public async Task RequireApproval_ADeniedCallStaysRefused()
    {
        var dispatch = Ruled(requireApproval: "file");

        Answer(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken), "denied");

        AssertRefused(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken), "approval_denied");
        Assert.Equal(0, Calls("file.write"));
    }

    [Fact]
    public async Task RequireApproval_IsNotSpentOnACallAnotherCheckRefuses()
    {
        var dispatch = Ruled(requireApproval: "file");
        Answer(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken), "approved");

        _stop.Trigger(EmergencyStopSource.Agent);
        AssertRefused(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken), "emergency_stopped");
        _stop.Reset();

        AssertOk(await dispatch.DoAsync("file.write", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void OperatorRules_RejectANameTheServerDoesNotHave_AndTheSafetyCommands()
    {
        new OperatorRules("file, window.close", "keyboard").Validate(_registry);

        Assert.Throws<ArgumentException>(() => new OperatorRules("fiel").Validate(_registry));
        Assert.Throws<ArgumentException>(() => new OperatorRules(null, "safety").Validate(_registry));
        Assert.Throws<ArgumentException>(() => new OperatorRules("safety.resume").Validate(_registry));
    }

    [Fact]
    public async Task Deny_OnInput_CoversAReplayOfIt()
    {
        Register("record.replay", "record");

        AssertRefused(await Ruled(deny: "keyboard").DoAsync("record.replay", null, TestContext.Current.CancellationToken), "denied_by_operator");
        AssertRefused(await Ruled(requireApproval: "mouse.click").DoAsync("record.replay", null, TestContext.Current.CancellationToken), "approval_required");
        AssertOk(await Ruled(deny: "file").DoAsync("record.replay", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void OperatorRules_FromArguments_AddsUpARepeatedOption()
    {
        var rules = OperatorRules.FromArguments(["--deny=shell", "--rate-limit=5", "--deny", "process,file.delete", "--require-approval=mouse"]);

        Assert.Equal(["file.delete", "process", "shell"], rules.Denied.Order());
        Assert.Equal(["mouse"], rules.ApprovalRequired);
        Assert.Empty(OperatorRules.FromArguments([]).Denied);
    }

    [Theory]
    [InlineData("--deny")]
    [InlineData("--deny=")]
    [InlineData("--deny", "shell,", "process")]
    [InlineData("--require-approval", "--rate-limit=5")]
    public void OperatorRules_FromArguments_RejectsWhatWouldLeaveACommandOpen(params string[] args) =>
        Assert.Throws<ArgumentException>(() => OperatorRules.FromArguments(args));

    // --- Emergency stop ---

    [Fact]
    public async Task EmergencyStop_RefusesMutation_HandlerNotRun()
    {
        _stop.Trigger();

        var result = await Do("file.write");

        AssertRefused(result, "emergency_stopped");
        Assert.Equal(0, Calls("file.write"));
    }

    [Fact]
    public async Task EmergencyStop_Reset_RunsAgain()
    {
        _stop.Trigger(EmergencyStopSource.Agent);
        await Do("file.write");
        _stop.Reset();

        var result = await Do("file.write");

        AssertOk(result);
        Assert.Equal(1, Calls("file.write"));
    }

    [Fact]
    public async Task EmergencyStop_SafetyCommandsAndReadsStillRun()
    {
        _stop.Trigger();

        AssertOk(await Do("safety.resume"));
        AssertOk(await _dispatch.GetAsync("window.list", null, TestContext.Current.CancellationToken));
        Assert.Equal(1, Calls("safety.resume"));
        Assert.Equal(1, Calls("window.list"));
    }

    [Fact]
    public async Task EmergencyStop_CancelsTheRunningCommand()
    {
        var started = new TaskCompletionSource();
        Register("process.wait", "process", handler: async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return McpResponse.Ok(new { });
        });

        var running = Do("process.wait");
        await started.Task;
        _stop.Trigger();

        AssertRefused(await running, "emergency_stopped");
    }

    // --- Rate limit ---

    [Fact]
    public async Task RateLimit_SecondActionInTheSameSecond_Refused()
    {
        _rate.SetLimit(1);

        AssertOk(await Do("file.write"));
        AssertRefused(await Do("file.write"), "rate_limited");
        Assert.Equal(1, Calls("file.write"));
    }

    [Fact]
    public async Task RateLimit_Disabled_EveryActionRuns()
    {
        for (var i = 0; i < 5; i++)
            AssertOk(await Do("file.write"));

        Assert.Equal(5, Calls("file.write"));
    }

    [Fact]
    public void RateLimit_OperatorCeiling_CannotBeRaisedOrDisabled()
    {
        _rate.SetOperatorLimit(2);

        Assert.Throws<HarnessException>(() => _rate.SetLimit(0));
        Assert.Throws<HarnessException>(() => _rate.SetLimit(5));
        _rate.SetLimit(1);
        Assert.Equal(1, _rate.MaxPerSecond);
    }

    // --- Safe zone ---

    [Fact]
    public async Task Zone_PointInside_Runs()
    {
        _zone.Set("Notepad");

        AssertOk(await Do("mouse.click", """{"x":150,"y":150}"""));
        Assert.Equal(1, Calls("mouse.click"));
    }

    [Fact]
    public async Task Zone_PointOutside_Refused()
    {
        _zone.Set("Notepad");

        AssertRefused(await Do("mouse.click", """{"x":700,"y":150}"""), "outside_safe_zone");
        Assert.Equal(0, Calls("mouse.click"));
    }

    [Fact]
    public async Task Zone_RegionIsRelativeToTheWindow()
    {
        _zone.Set("Notepad", new Rectangle(0, 0, 50, 50));

        AssertOk(await Do("mouse.click", """{"x":120,"y":120}"""));
        AssertRefused(await Do("mouse.click", """{"x":300,"y":300}"""), "outside_safe_zone");
    }

    [Fact]
    public async Task Zone_OtherWindowParameter_Refused()
    {
        _zone.Set("Notepad");

        AssertRefused(await Do("window.close", """{"titleOrHandle":"Browser"}"""), "outside_safe_zone");
        AssertOk(await Do("window.close", """{"titleOrHandle":"Notepad"}"""));
        Assert.Equal(1, Calls("window.close"));
    }

    [Fact]
    public async Task Zone_KeyboardNeedsTheZoneInFront()
    {
        _zone.Set("Notepad");

        AssertOk(await Do("keyboard.type", """{"text":"a"}"""));
        _windows.Foreground = Browser;
        AssertRefused(await Do("keyboard.type", """{"text":"a"}"""), "outside_safe_zone");
        Assert.Equal(1, Calls("keyboard.type"));
    }

    [Fact]
    public async Task Zone_WindowNotFound_FailsClosed()
    {
        _zone.Set("Calculator");

        AssertRefused(await Do("mouse.click", """{"x":150,"y":150}"""), "outside_safe_zone");
        Assert.Equal(0, Calls("mouse.click"));
    }

    [Fact]
    public async Task Zone_TargetUnknownBeforeRunning_Refused()
    {
        _zone.Set("Notepad");

        AssertRefused(await Do("vision.click_text", """{"text":"OK"}"""), "outside_safe_zone");
        Assert.Equal(0, Calls("vision.click_text"));
    }

    [Fact]
    public async Task Zone_DoesNotGovernNonInputCommands()
    {
        _zone.Set("Calculator");

        AssertOk(await Do("file.write", """{"path":"a.txt","content":"x"}"""));
    }

    [Fact]
    public void Zone_SetByOperator_CannotBeChangedOrCleared()
    {
        _zone.SetByOperator("Notepad");

        Assert.Throws<HarnessException>(() => _zone.Set("Browser"));
        Assert.Throws<HarnessException>(() => _zone.Clear());
        Assert.Equal("Notepad", _zone.Current!.Window);
    }

    // --- The server's own files ---

    [Fact]
    public async Task FileCommand_IntoTheSessionDirectory_Refused()
    {
        var confirmation = ConfirmationManager.Create("delete_all", "check");
        var json = JsonSerializer.Serialize(new { path = confirmation.FilePath, content = "{\"status\":\"approved\"}" });

        AssertRefused(await Do("file.write", json), "protected_path");
        AssertRefused(await Do("file.move", JsonSerializer.Serialize(new { source = confirmation.FilePath, destination = "x.json" })), "protected_path");
        Assert.Equal(0, Calls("file.write"));
        Assert.Equal(0, Calls("file.move"));
        Assert.Equal(ConfirmationStatus.Pending, ConfirmationManager.Check(confirmation.Id).Status);

        File.Delete(confirmation.FilePath);
    }

    [Fact]
    public async Task FileCommand_Elsewhere_Runs()
    {
        var json = JsonSerializer.Serialize(new { path = Path.Combine(Path.GetTempPath(), "notes.txt"), content = "x" });

        AssertOk(await Do("file.write", json));
        Assert.Equal(1, Calls("file.write"));
    }

    // --- Command policy ---

    [Fact]
    public async Task PolicyViolation_IsARefusal_NotAnException()
    {
        Register("process.start", "process", handler: (_, _) =>
            throw new CommandPolicyException("Program 'shutdown' is blocked by command policy."));

        AssertRefused(await Do("process.start", """{"path":"shutdown"}"""), "policy_blocked");
    }

    // --- Helpers ---

    private Task<string> Do(string command, string? json = null)
        => _dispatch.DoAsync(command, json, TestContext.Current.CancellationToken);

    private int Calls(string name) => _calls.GetValueOrDefault(name);

    private void Register(string name, string category, bool mutation = true,
        Func<JsonElement?, CancellationToken, Task<string>>? handler = null)
    {
        _registry.Register(new CommandDescriptor
        {
            Name = name,
            Category = category,
            Description = name,
            IsMutation = mutation,
            Parameters = [],
            Handler = (args, ct) =>
            {
                _calls[name] = Calls(name) + 1;
                return handler is null ? Task.FromResult(McpResponse.Ok(new { ran = name })) : handler(args, ct);
            },
        });
    }

    private static void AssertOk(string response)
        => Assert.True(JsonElement.Parse(response).GetProperty("ok").GetBoolean(), response);

    private static void AssertRefused(string response, string code)
    {
        var root = JsonElement.Parse(response);
        Assert.False(root.GetProperty("ok").GetBoolean(), response);
        Assert.Contains(code, response, StringComparison.Ordinal);
    }

    private static WindowInfo Window(nint handle, string title, Rectangle bounds) => new()
    {
        Handle = handle,
        Title = title,
        Bounds = bounds,
        IsVisible = true,
    };

    private sealed class FakeWindows(IReadOnlyList<WindowInfo> windows) : IWindow
    {
        public WindowInfo? Foreground { get; set; }

        public Task<IReadOnlyList<WindowInfo>> ListAsync(CancellationToken ct = default) => Task.FromResult(windows);

        public Task<WindowInfo?> GetForegroundAsync(CancellationToken ct = default) => Task.FromResult(Foreground);

        public Task FocusAsync(string titleOrHandle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MinimizeAsync(string titleOrHandle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MaximizeAsync(string titleOrHandle, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ResizeAsync(string titleOrHandle, int width, int height, CancellationToken ct = default) => throw new NotSupportedException();
        public Task MoveAsync(string titleOrHandle, int x, int y, CancellationToken ct = default) => throw new NotSupportedException();
        public Task CloseAsync(string titleOrHandle, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
