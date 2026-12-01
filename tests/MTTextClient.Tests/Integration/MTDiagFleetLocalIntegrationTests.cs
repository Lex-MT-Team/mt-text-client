extern alias companion;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MTShared.Types;
using MTTextClient.Core;
using MTTextClient.Core.Diagnostics;
using Newtonsoft.Json.Linq;
using Xunit;
using Xunit.Abstractions;
using NativeCompanionServer = companion::MTTextClient.Core.Diagnostics.Companion.NativeCompanionServer;

namespace MTTextClient.Tests.Integration;

public sealed class MTDiagFleetLocalIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public MTDiagFleetLocalIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task Tracer_NinthHealthRequest_RemainsResponsive()
    {
        using var fixture = new Fixture();
        await fixture.StartAsync();
        var collector = new DiagnosticFleetCollector(new MtDiagClient());

        foreach (ServerProfile[] batch in new[]
        {
            fixture.Profiles.Take(8).ToArray(),
            fixture.Profiles.Skip(8).Take(1).ToArray()
        })
        {
            DiagnosticFleetResult result = await collector.CollectAsync(
                new DiagnosticFleetRequest(batch.Select(item => item.Name).ToArray(), DiagnosticRequest.Health(), null, 8, TimeSpan.FromSeconds(3), false), fixture.Profiles, CancellationToken.None);
            result.Rows.Should().OnlyContain(row => row.Result != null && row.Result.Kind == DiagnosticResultKind.Success);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task Tracer_ActualSeventySevenListeners_AreBoundedAndAttributed()
    {
        using var fixture = new Fixture();
        await fixture.StartAsync();
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            var collector = new DiagnosticFleetCollector(new MtDiagClient());
            DiagnosticFleetResult result = await collector.CollectAsync(
                new DiagnosticFleetRequest(fixture.Profiles.Select(item => item.Name).ToArray(), DiagnosticRequest.Health(), null, DiagnosticFleetRequest.DefaultConcurrency, DiagnosticFleetRequest.DefaultDeadline, false), fixture.Profiles, CancellationToken.None);
            IReadOnlyList<DiagnosticFleetRow> rows = result.Rows;
            WriteFleetEvidence("health-77", elapsed, result);

            rows.Should().HaveCount(77);
            elapsed.Elapsed.Should().BeLessThan(DiagnosticFleetRequest.DefaultDeadline);
            rows.All(row => row.Result is not null && row.Result.Kind == DiagnosticResultKind.Success && row.Attempts.Count == 1).Should().BeTrue();
            foreach (DiagnosticFleetRow row in rows)
            {
                row.Result!.Profile.Should().Be(row.RequestedProfile);
                row.Result.Source.Should().Be("companion");
            }
        }
        finally
        {
            await fixture.StopAsync();
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task ActualSeventySevenListeners_LogsKeepEachProfileSourceMarkerIsolated()
    {
        using var fixture = new Fixture();
        await fixture.StartAsync();
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            var collector = new DiagnosticFleetCollector(new MtDiagClient());
            DiagnosticFleetResult result = await collector.CollectAsync(
                new DiagnosticFleetRequest(fixture.Profiles.Select(item => item.Name).ToArray(), DiagnosticRequest.Logs(1, null), null, DiagnosticFleetRequest.DefaultConcurrency, DiagnosticFleetRequest.DefaultDeadline, false), fixture.Profiles, CancellationToken.None);
            WriteFleetEvidence("logs-77", elapsed, result);

            result.Rows.Should().HaveCount(77);
            elapsed.Elapsed.Should().BeLessThan(DiagnosticFleetRequest.DefaultDeadline);
            result.Coverage.Validated.Should().Be(77);
            result.Coverage.SourceAvailable.Should().Be(77);
            result.Coverage.SourceUnavailable.Should().Be(0);
            result.Coverage.Attempted.Should().Be(77);
            foreach (DiagnosticFleetRow row in result.Rows)
            {
                row.Result.Should().NotBeNull();
                row.Result!.Kind.Should().Be(DiagnosticResultKind.Success);
                row.Result.Profile.Should().Be(row.RequestedProfile);
                row.Result.Source.Should().Be("companion");
                row.Attempts.Should().ContainSingle();
                string evidence = ((JObject)row.Result.Data!)["lines"]!.ToString();
                string marker = row.RequestedProfile + " marker";
                evidence.Should().Contain(marker);
                fixture.Profiles.Where(profile => profile.Name != row.RequestedProfile)
                    .All(profile => !evidence.Contains(profile.Name + " marker", StringComparison.Ordinal))
                    .Should().BeTrue("each listener may expose only its own configured log evidence");
            }
        }
        finally
        {
            await fixture.StopAsync();
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task HistoryFleet77NativeListenersHaveIndependentCursorsAndExactMarkers()
    {
        using var fixture = new Fixture(); fixture.WriteHistory(); await fixture.StartAsync();
        try
        {
            var client = new MtDiagClient(); var collector = new DiagnosticFleetCollector(client);
            var queries = fixture.Profiles.ToDictionary(p => p.Name, p => new DiagnosticHistoryQuery("logs", DateTimeOffset.Parse("2026-01-01T00:00:00Z"), DateTimeOffset.Parse("2026-01-03T00:00:00Z"), 1, Guid.NewGuid().ToString("N")));
            var pending = new HashSet<string>(queries.Keys, StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            var markers = fixture.Profiles.ToDictionary(p => p.Name, _ => new List<string>(), StringComparer.Ordinal);
            int found = 0;
            for (int batch = 0; batch < 3 && pending.Count > 0; batch++)
            {
                var batchQueries = pending.ToDictionary(name => name, name => queries[name], StringComparer.Ordinal);
                var result = await collector.CollectAsync(new DiagnosticFleetRequest(batchQueries.Keys.ToArray(), DiagnosticRequest.HistoryRequest(batchQueries.Values.First()), null, 4, TimeSpan.FromSeconds(60), true) { HistoryQueries = batchQueries }, fixture.Profiles, CancellationToken.None);
                result.Coverage.Validated.Should().Be(pending.Count, "batch {0}; errors {1}", batch, string.Join(",", result.Rows.Select(r => r.Result?.Error ?? r.Result?.Code ?? r.Code)));
                result.Rows.Should().HaveCount(pending.Count);
                foreach (var row in result.Rows)
                {
                    row.Result.Should().NotBeNull();
                    row.Result!.Kind.Should().Be(DiagnosticResultKind.Success);
                    JObject page = (JObject)row.Result.Data!;
                    if (batch == 0) cursors.Add(page["cursor"]!.Value<string>()!).Should().BeTrue("each profile gets its own history cursor");
                    foreach (JToken record in page["records"]!)
                    {
                        string text = record["text"]!.Value<string>()!;
                        string prefix = row.RequestedProfile + " marker-";
                        text.Should().Contain(prefix);
                        string marker = text.Substring(text.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length);
                        marker.Should().BeOneOf("0", "1");
                        markers[row.RequestedProfile].Add(marker);
                        found++;
                    }
                    bool more = page["has_more"]!.Value<bool>();
                    JToken next = page["next_sequence"]!;
                    if (more)
                    {
                        next.Type.Should().Be(JTokenType.Integer, "an open page reports the next sequence");
                        long nextSequence = next.Value<long>();
                        nextSequence.Should().BeGreaterThan(queries[row.RequestedProfile].Sequence, "a cursor must advance without replaying a page");
                        queries[row.RequestedProfile] = queries[row.RequestedProfile] with { Cursor = page["cursor"]!.Value<string>(), Sequence = nextSequence };
                    }
                    else
                    {
                        next.Type.Should().Be(JTokenType.Null, "a terminal page reports no next sequence");
                        page["complete"]!.Value<bool>().Should().BeTrue();
                        pending.Remove(row.RequestedProfile).Should().BeTrue("a terminal profile stops being queried");
                    }
                }
                if (batch == 2) pending.Should().BeEmpty("three pages are enough for two records per profile");
            }
            pending.Should().BeEmpty("every profile must reach terminal completion");
            found.Should().Be(154);
            AssertExactHistoryMarkers(markers, fixture.Profiles.Select(p => p.Name));
        }
        finally { await fixture.StopAsync(); }
    }

    [Fact]
    [Trait("Category", "Static")]
    public void HistoryEvidenceRejectsDuplicateAndOmissionAtTheSameTotal()
    {
        var markers = Enumerable.Range(0, 77).ToDictionary(
            index => "fleet-" + index.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
            _ => new List<string> { "0", "1" },
            StringComparer.Ordinal);
        markers["fleet-000"] = new List<string> { "0", "0" };
        markers["fleet-001"] = new List<string> { "1", "1" };
        markers.Values.Sum(item => item.Count).Should().Be(154, "the negative control keeps the same global total");
        Action verify = () => AssertExactHistoryMarkers(markers, markers.Keys);
        verify.Should().Throw<Exception>("duplicate/replay and omission must fail even when the total is 154");
    }

    private static void AssertExactHistoryMarkers(IReadOnlyDictionary<string, List<string>> markers, IEnumerable<string> profiles)
    {
        foreach (string profile in profiles)
        {
            markers[profile].OrderBy(item => item, StringComparer.Ordinal).Should()
                .Equal(new[] { "0", "1" }, "profile {0} must expose marker-0 and marker-1 exactly once", profile);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task HistoryAfterBindRetryKeepsCommittedRecords()
    {
        using var fixture = new Fixture();
        fixture.WriteHistory();
        using var occupied = fixture.OccupyDiagnosticPort(0);
        await fixture.StartAsync();
        fixture.StartupFailures.Should().ContainSingle("the companion reported the port as taken, so the fixture retried on fresh ports");
        try
        {
            ServerProfile profile = fixture.Profiles[0];
            var query = new DiagnosticHistoryQuery("logs", DateTimeOffset.Parse("2026-01-01T00:00:00Z"), DateTimeOffset.Parse("2026-01-03T00:00:00Z"), 1, Guid.NewGuid().ToString("N"));
            var queries = new Dictionary<string, DiagnosticHistoryQuery> { [profile.Name] = query };
            DiagnosticFleetResult result = await new DiagnosticFleetCollector(new MtDiagClient()).CollectAsync(new DiagnosticFleetRequest(new[] { profile.Name }, DiagnosticRequest.HistoryRequest(query), null, 1, TimeSpan.FromSeconds(15), false) { HistoryQueries = queries }, new[] { profile }, CancellationToken.None);
            result.Coverage.Validated.Should().Be(1);
            JObject page = (JObject)result.Rows[0].Result!.Data!;
            page["records"]!.Should().ContainSingle("a bind retry must not overwrite the committed log lines");
            page["records"]![0]!["text"]!.Value<string>().Should().Contain("marker-0");
            page["next_sequence"]!.Type.Should().Be(JTokenType.Integer, "the first of two committed records leaves the cursor open");
        }
        finally { await fixture.StopAsync(); }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task AddressInUseStartup_IsRetriedOnFreshPorts()
    {
        using var fixture = new Fixture();
        using var occupied = fixture.OccupyDiagnosticPort(0);

        await fixture.StartAsync();

        fixture.StartupFailures.Should().ContainSingle("the companion reported the port as taken, so the fixture retried on fresh ports");
        fixture.StartupFailures[0].Should().Contain("bind-failure");
        try
        {
            var collector = new DiagnosticFleetCollector(new MtDiagClient());
            DiagnosticFleetResult result = await collector.CollectAsync(new DiagnosticFleetRequest(new[] { fixture.Profiles[0].Name }, DiagnosticRequest.Health(), null, 1, TimeSpan.FromSeconds(10), false), fixture.Profiles, CancellationToken.None);
            result.Coverage.Validated.Should().Be(1);
        }
        finally { await fixture.StopAsync(); }
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Category", "PosixOnly")]
    public async Task NonBindStartupFailure_IsNotRetried()
    {
        using var fixture = new Fixture();
        fixture.RemoveAuthFile(0);

        Func<Task> start = async () => await fixture.StartAsync();

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*exited before readiness*");
        fixture.StartupFailures.Should().BeEmpty("a configuration or auth refusal is not a port race and must not be retried");
    }

    private void WriteFleetEvidence(string scenario, Stopwatch elapsed, DiagnosticFleetResult result)
    {
        _output.WriteLine(
            "scenario={0}; elapsed_ms={1}; requested={2}; completed={3}; validated={4}; source_available={5}; source_unavailable={6}; recovered={7}; attempts={8}",
            scenario,
            elapsed.ElapsedMilliseconds,
            result.Coverage.Requested,
            result.Coverage.Completed,
            result.Coverage.Validated,
            result.Coverage.SourceAvailable,
            result.Coverage.SourceUnavailable,
            result.Coverage.Recovered,
            result.Coverage.Attempted);
    }

    private sealed class Fixture : IDisposable
    {
        private const int MaximumExceptionTypeCharacters = 128;
        private const string SystemExceptionPrefix = "System.";
        private const string StartupFailureMessage = "Companion startup failed.";
        private const string BindFailureMessage = "Companion startup failed. Diagnostic listener port unavailable.";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "mtdiag-fleet-" + Guid.NewGuid().ToString("N"));
        private readonly string _config;
        private readonly object _stderrGate = new();
        private readonly StringBuilder _stderrExceptionCandidate = new();
        private readonly List<Socket> _reservedSockets = new();
        private readonly List<string> _startupFailures = new();
        private readonly StringBuilder _stderrTail = new();
        private Process? _process;
        private Task? _standardOutputDrain;
        private Task? _standardErrorDrain;
        private int _systemPrefixOffset;
        private int _startupFailureOffset;
        private int _bindFailureOffset;
        private bool _capturingExceptionType;
        private bool _startupFailureObserved;
        private bool _bindFailureObserved;
        private string? _stderrExceptionType;

        internal Fixture()
        {
            Directory.CreateDirectory(_root);
            Profiles = new List<ServerProfile>();
            _config = Path.Combine(_root, "companion.json");
            WriteConfiguration();
        }

        private void WriteConfiguration()
        {
            CloseReservedPorts();
            Profiles.Clear();
            var configurations = new JArray();
            var reservedPorts = new HashSet<int>();
            for (int index = 0; index < 77; index++)
            {
                string name = "fleet-" + index.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
                int port = ReservePort(reservedPorts);
                string token = "synthetic-token-" + index.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
                string auth = Path.Combine("auth", name, "core.auth");
                string authPath = Path.Combine(_root, auth);
                Directory.CreateDirectory(Path.GetDirectoryName(authPath)!);
                File.WriteAllText(authPath, "CLIENT:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(token)) + Environment.NewLine);
                OwnerOnly(authPath);
                string log = Path.Combine("logs", name + ".log");
                string logPath = Path.Combine(_root, log);
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                // A bind retry re-runs this method; it must not overwrite log lines a test already committed.
                if (!File.Exists(logPath)) File.WriteAllText(logPath, name + " marker");
                configurations.Add(new JObject { ["name"] = name, ["exchange"] = "BINANCE", ["corePort"] = 40000 + index, ["diagnosticPort"] = port, ["coreAuthPath"] = auth, ["logRoots"] = new JArray("logs"), ["logGlobs"] = new JArray(name + ".log"), ["guardianSnapshotPath"] = "guardian.snapshot", ["guardianEventPath"] = "guardian.events" });
                Profiles.Add(new ServerProfile { Name = name, Address = "127.0.0.1", Port = 40000 + index, ClientToken = token, Exchange = ExchangeType.BINANCE, Tags = new Dictionary<string, string> { ["mtdiag_port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) } });
            }
            File.WriteAllText(Path.Combine(_root, "guardian.snapshot"), "snapshot");
            File.WriteAllText(Path.Combine(_root, "guardian.events"), "event");
            File.WriteAllText(_config, new JObject { ["profiles"] = configurations }.ToString());
            OwnerOnly(_config);
        }

        private void CloseReservedPorts()
        {
            foreach (Socket socket in _reservedSockets)
            {
                try { socket.Dispose(); } catch (ObjectDisposedException) { }
            }
            _reservedSockets.Clear();
        }

        internal void WriteHistory()
        {
            foreach (var profile in Profiles) File.WriteAllLines(Path.Combine(_root, "logs", profile.Name + ".log"), Enumerable.Range(0, 2).Select(i => "2026-01-01T08:00:00Z " + profile.Name + " marker-" + i));
        }

        internal List<ServerProfile> Profiles { get; }

        internal IReadOnlyList<string> StartupFailures
        {
            get
            {
                lock (_stderrGate)
                {
                    return _startupFailures.ToArray();
                }
            }
        }

        internal string StderrTail()
        {
            lock (_stderrGate)
            {
                return _stderrTail.ToString().Replace("\r", "\\r").Replace("\n", "\\n");
            }
        }

        /// <summary>Hand one profile's reserved socket to the caller so the companion loses the bind.</summary>
        internal IDisposable OccupyDiagnosticPort(int index)
        {
            // Reuse the reservation socket instead of closing it and binding a fresh one. Between a
            // close and a re-bind, another fixture's port scan can take the freed port from the same
            // band; the occupy then fails with EADDRINUSE before the companion has even started.
            int port = int.Parse(Profiles[index].Tags["mtdiag_port"], System.Globalization.CultureInfo.InvariantCulture);
            for (int socketIndex = _reservedSockets.Count - 1; socketIndex >= 0; socketIndex--)
            {
                Socket socket = _reservedSockets[socketIndex];
                if (socket.LocalEndPoint is IPEndPoint endPoint && endPoint.Port == port)
                {
                    _reservedSockets.RemoveAt(socketIndex);
                    return new SocketLease(socket);
                }
            }
            throw new InvalidOperationException("No live reservation for " + Profiles[index].Name + " on port " + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }

        private sealed class SocketLease : IDisposable
        {
            private readonly Socket _socket;

            internal SocketLease(Socket socket) => _socket = socket;

            public void Dispose() => _socket.Dispose();
        }

        /// <summary>Removes one auth file so the companion refuses configuration instead of binding.</summary>
        internal void RemoveAuthFile(int index)
        {
            string path = Path.Combine(_root, "auth", Profiles[index].Name, "core.auth");
            File.Delete(path);
        }

        internal string? StderrExceptionType
        {
            get
            {
                lock (_stderrGate)
                {
                    return _stderrExceptionType;
                }
            }
        }

        internal string? StderrFailureCategory
        {
            get
            {
                lock (_stderrGate)
                {
                    return _stderrExceptionType ?? (_startupFailureObserved ? "companion-startup-failed" : null);
                }
            }
        }

        internal async Task StartAsync()
        {
            for (int attempt = 1; ; attempt++)
            {
                CloseReservedPorts();
                _process = Process.Start(new ProcessStartInfo("dotnet", $"\"{typeof(NativeCompanionServer).Assembly.Location}\" --config \"{_config}\"") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
                _process.Should().NotBeNull();
                _standardOutputDrain = DrainAsync(_process!.StandardOutput);
                _standardErrorDrain = DrainAsync(_process.StandardError, CaptureStderrExceptionType);
                try
                {
                    await WaitForReadinessAsync();
                    return;
                }
                catch (InvalidOperationException) when (attempt < 2 && _bindFailureObserved)
                {
                    // A port reserved by bind-to-zero can be taken by another listener between the
                    // close and the companion's bind. Re-pick ports and retry only when the
                    // companion itself reported the port as taken; a configuration, auth or other
                    // transport failure is a real defect and must surface on the first attempt.
                    if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true);
                    _process?.WaitForExit(5000);
                    _process?.Dispose();
                    _process = null;
                    await AwaitDrainsAsync();
                    _startupFailures.Add("attempt " + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": " + (StderrFailureCategory ?? "none") + " (bind-failure) stderr=" + StderrTail());
                    _standardOutputDrain = null;
                    _standardErrorDrain = null;
                    _startupFailureObserved = false;
                    _bindFailureObserved = false;
                    _stderrExceptionType = null;
                    _startupFailureOffset = 0;
                    _bindFailureOffset = 0;
                    _systemPrefixOffset = 0;
                    _capturingExceptionType = false;
                    _stderrExceptionCandidate.Clear();
                    WriteConfiguration();
                    await Task.Delay(200);
                }
            }
        }

        private async Task WaitForReadinessAsync()
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (wait.Elapsed < TimeSpan.FromSeconds(8))
            {
                if (_process!.HasExited)
                {
                    await AwaitDrainsAsync();
                    throw new InvalidOperationException("Synthetic fleet companion exited before readiness: exit=" + _process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", diagnostic=" + (StderrFailureCategory ?? "none") + ", stderr=" + StderrTail());
                }
                ServerProfile first = Profiles[0];
                int port = int.Parse(first.Tags["mtdiag_port"], System.Globalization.CultureInfo.InvariantCulture);
                DiagnosticResult result = await new MtDiagClient().ExecuteAsync(first, new DiagnosticRoute(first.Address, port, "tag"), DiagnosticRequest.Capabilities(), new DiagnosticIdentityEvidence(first.Name, null, Profiles.Select(item => item.Name).ToArray()), TimeSpan.FromSeconds(1), CancellationToken.None);
                if (result.Kind == DiagnosticResultKind.Success) return;
                await Task.Delay(50);
            }
            throw new TimeoutException("Synthetic fleet companion did not become ready.");
        }

        public void Dispose()
        {
            if (_process is not null && !_process.HasExited) { _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); }
            AwaitDrainsAsync().GetAwaiter().GetResult();
            _process?.Dispose();
            CloseReservedPorts();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        internal async Task StopAsync()
        {
            if (_process is null || _process.HasExited) return;
            using var shutdownDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (OperatingSystem.IsWindows())
            {
                _process.Kill(entireProcessTree: true);
            }
            else
            {
                using Process signal = Process.Start(new ProcessStartInfo("kill", "-TERM " + _process.Id) { UseShellExecute = false })!;
                await signal.WaitForExitAsync(shutdownDeadline.Token);
            }
            await _process.WaitForExitAsync(shutdownDeadline.Token);
            if (!OperatingSystem.IsWindows()) _process.ExitCode.Should().Be(0);
        }

        private static async Task DrainAsync(StreamReader stream, Action<char>? onCharacter = null)
        {
            var buffer = new char[1024];
            while (true)
            {
                int read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read == 0) return;
                if (onCharacter is not null)
                {
                    for (int index = 0; index < read; index++) onCharacter(buffer[index]);
                }
            }
        }

        private async Task AwaitDrainsAsync()
        {
            if (_standardOutputDrain is not null && _standardErrorDrain is not null) await Task.WhenAll(_standardOutputDrain, _standardErrorDrain).ConfigureAwait(false);
        }

        private void CaptureStderrExceptionType(char character)
        {
            lock (_stderrGate)
            {
                _stderrTail.Append(character);
                if (_stderrTail.Length > 4096) _stderrTail.Remove(0, _stderrTail.Length - 4096);
                if (!_startupFailureObserved)
                {
                    _startupFailureOffset = character == StartupFailureMessage[_startupFailureOffset]
                        ? _startupFailureOffset + 1
                        : character == StartupFailureMessage[0] ? 1 : 0;
                    if (_startupFailureOffset == StartupFailureMessage.Length)
                    {
                        _startupFailureObserved = true;
                        _startupFailureOffset = 0;
                    }
                }

                if (!_bindFailureObserved)
                {
                    _bindFailureOffset = character == BindFailureMessage[_bindFailureOffset]
                        ? _bindFailureOffset + 1
                        : character == BindFailureMessage[0] ? 1 : 0;
                    if (_bindFailureOffset == BindFailureMessage.Length)
                    {
                        _bindFailureObserved = true;
                        _bindFailureOffset = 0;
                    }
                }

                if (_capturingExceptionType)
                {
                    if (char.IsLetterOrDigit(character) || character == '.')
                    {
                        if (_stderrExceptionCandidate.Length < MaximumExceptionTypeCharacters) _stderrExceptionCandidate.Append(character);
                        return;
                    }
                    CompleteExceptionCandidate();
                }

                _systemPrefixOffset = character == SystemExceptionPrefix[_systemPrefixOffset]
                    ? _systemPrefixOffset + 1
                    : character == SystemExceptionPrefix[0] ? 1 : 0;
                if (_systemPrefixOffset == SystemExceptionPrefix.Length)
                {
                    _systemPrefixOffset = 0;
                    _capturingExceptionType = true;
                    _stderrExceptionCandidate.Clear();
                    _stderrExceptionCandidate.Append(SystemExceptionPrefix);
                }
            }
        }

        private void CompleteExceptionCandidate()
        {
            _capturingExceptionType = false;
            string candidate = _stderrExceptionCandidate.ToString();
            if (candidate.EndsWith("Exception", StringComparison.Ordinal)) _stderrExceptionType ??= candidate;
            _stderrExceptionCandidate.Clear();
        }

        // Candidates come from a range the kernel does not hand out on bind-to-zero
        // (ip_local_port_range is 32768-60999 on this host). The previous scheme reserved an
        // ephemeral port and closed it before the companion bound it, so any unrelated socket in
        // that window could take one of the 77 ports and the companion exited after its own three
        // bind attempts. The reserve-then-release handoff stays the same; only the allocator the
        // candidates compete with is removed.
        private const int CandidatePortBase = 20000;
        private const int CandidatePortCeiling = 30000;
        private static int _candidatePortCursor = CandidatePortBase;

        private static int NextCandidatePort()
        {
            int candidate = Interlocked.Increment(ref _candidatePortCursor);
            if (candidate >= CandidatePortCeiling) candidate = CandidatePortBase;
            return candidate;
        }

        private int ReservePort(ISet<int> reservedPorts)
        {
            for (int attempt = 0; attempt < CandidatePortCeiling - CandidatePortBase; attempt++)
            {
                int port = NextCandidatePort();
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                }
                catch (SocketException)
                {
                    socket.Dispose();
                    continue;
                }
                if (reservedPorts.Add(port))
                {
                    // The socket stays bound until the companion is spawned, so a second
                    // reservation in this run cannot be handed the same port.
                    _reservedSockets.Add(socket);
                    return port;
                }
                socket.Dispose();
            }
            throw new InvalidOperationException("No free diagnostic port in " + CandidatePortBase.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + CandidatePortCeiling.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }

        private static void OwnerOnly(string path)
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

}
