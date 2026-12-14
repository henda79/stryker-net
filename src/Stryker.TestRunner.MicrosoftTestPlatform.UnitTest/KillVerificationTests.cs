using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Shouldly;
using Stryker.Abstractions;
using Stryker.Abstractions.Testing;
using Stryker.TestRunner.MicrosoftTestPlatform.Models;
using Stryker.TestRunner.Results;
using Stryker.TestRunner.Tests;

namespace Stryker.TestRunner.MicrosoftTestPlatform.UnitTest;

/// <summary>A test host lives on from one mutant to the next: a failure is a kill only when the mutant caused it.</summary>
[TestClass]
public class KillVerificationTests
{
    private const string Assembly = "/tests.dll";

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldReportAKill_WhenTheTestFailsOnlyWithTheMutant()
    {
        using var runner = new HostRunner(["Good"], (test, mutant, _) => mutant == 7);

        var (killers, result) = await runner.TestAsync(7);

        killers.ShouldBe(["Good"]);
        result.FailingTests.GetIdentifiers().ShouldBe(["Good"]);
        runner.HostsReplaced.ShouldBe(0);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldReportNoKill_WhenTheTestFailsInAHostThatRanItBefore()
    {
        // a static holding the id of a row in the database the last run made
        using var runner = new HostRunner(["CachesAnId"], (_, _, earlierRuns) => earlierRuns > 0);
        await runner.TestAsync(6);

        var (killers, result) = await runner.TestAsync(7);

        killers.ShouldBeEmpty();
        result.FailingTests.Count.ShouldBe(0);
        result.FailingTests.IsEveryTest.ShouldBeFalse();
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldStillReportAKill_WhenSuchATestFailsWithTheMutantInAFreshHost()
    {
        // it fails whatever the mutant once the host has run it, and catches mutant 7 all the same
        using var runner = new HostRunner(["CachesAnId"], (_, mutant, earlierRuns) => earlierRuns > 0 || mutant == 7);
        await runner.TestAsync(6);

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBe(["CachesAnId"]);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldLeaveOutTheTestsThatFailAnyway_WhenAnotherCaughtTheMutant()
    {
        using var runner = new HostRunner(["CachesAnId", "Good"], (test, mutant, earlierRuns) => test == "Good" ? mutant == 7 : earlierRuns > 0);
        await runner.TestAsync(6);

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBe(["Good"]);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldReportNoKill_WhenTheTestFailedOnlyOnce()
    {
        var failures = 1;
        using var runner = new HostRunner(["NowAndThen"], (_, _, _) => failures-- > 0);

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBeEmpty();
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldRunAFewOfTheFailedTestsAgain_WhenTheMutantFailsThemAll()
    {
        var tests = Enumerable.Range(0, 500).Select(i => $"Test{i}").ToArray();
        using var runner = new HostRunner(tests, (_, mutant, _) => mutant == 7);

        var (killers, _) = await runner.TestAsync(7);

        killers.Count.ShouldBe(500);
        runner.Runs.ShouldBe([500, KillVerifier.SampleSize, KillVerifier.SampleSize]);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldFindTheKiller_WhenManyTestsFailAnywayAheadOfIt()
    {
        var tests = Enumerable.Range(0, 40).Select(i => $"CachesAnId{i}").Append("Good").ToArray();
        using var runner = new HostRunner(tests, (test, mutant, earlierRuns) => test == "Good" ? mutant == 7 : earlierRuns > 0);
        await runner.TestAsync(6);

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldContain("Good");
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldGoStraightToAFreshHost_WhenOnlyTestsKnownToFailAnywayFailed()
    {
        using var runner = new HostRunner(["CachesAnId"], (_, _, earlierRuns) => earlierRuns > 0);
        await runner.TestAsync(5);
        await runner.TestAsync(6);
        runner.Runs.Clear();

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBeEmpty();
        runner.Runs.Count.ShouldBe(2);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldRunNothingAgain_WhenNoTestFailed()
    {
        using var runner = new HostRunner(["Good"], (_, _, _) => false);

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBeEmpty();
        runner.Runs.ShouldBe([1]);
    }

    [TestMethod, Timeout(5000)]
    public async Task TestMultipleMutantsAsync_ShouldKeepTheKill_WhenTheHostCrashesAsTheTestsRunAgain()
    {
        using var runner = new HostRunner(["Good"], (_, _, earlierRuns) => earlierRuns == 0) { CrashesFromRun = 2 };

        var (killers, _) = await runner.TestAsync(7);

        killers.ShouldBe(["Good"]);
    }

    /// <summary>A runner whose host is a function of the test, the active mutant and how often the host ran that test before.</summary>
    private sealed class HostRunner : MicrosoftTestingPlatformRunner
    {
        private readonly string[] _tests;
        private readonly Func<string, int, int, bool> _fails;
        private readonly Dictionary<string, int> _ranInThisHost = [];

        public HostRunner(string[] tests, Func<string, int, int, bool> fails)
            : base(0, [], [], new TestSet(), new object(), NullLogger.Instance)
        {
            _tests = tests;
            _fails = fails;
        }

        public List<int> Runs { get; } = [];
        public int HostsReplaced { get; private set; }
        public int CrashesFromRun { get; init; } = int.MaxValue;

        public async Task<(List<string> Killers, ITestRunResult Result)> TestAsync(int mutantId)
        {
            var mutant = new Mock<IMutant>();
            mutant.Setup(m => m.Id).Returns(mutantId);
            mutant.Setup(m => m.AssessingTests).Returns(new TestIdentifierList(_tests));
            var project = new Mock<IProjectAndTests>();
            project.Setup(p => p.GetTestAssemblies()).Returns([Assembly]);

            List<string>? killers = null;
            var result = await TestMultipleMutantsAsync(project.Object, null, [mutant.Object], (_, failed, _, _) =>
            {
                killers.ShouldBeNull("the mutant is reported once");
                killers = failed.GetIdentifiers().ToList();
                return true;
            });
            return (killers.ShouldNotBeNull(), result);
        }

        internal override Task ReplaceHostAsync(string assembly)
        {
            HostsReplaced++;
            _ranInThisHost.Clear();
            return Task.CompletedTask;
        }

        internal override Task<(TestRunResult? Result, bool TimedOut, List<TestNode>? DiscoveredTests)> RunAssemblyTestsAsync(
            string assembly, ITimeoutValueCalculator? timeoutCalc, IReadOnlyList<IMutant>? mutants = null, Func<TestNode, bool>? testUidFilter = null)
        {
            var nodes = _tests.Select(t => new TestNode(t, t, "test", "discovered")).Where(n => testUidFilter?.Invoke(n) ?? true).ToList();
            Runs.Add(nodes.Count);
            if (Runs.Count >= CrashesFromRun)
            {
                return Task.FromResult<(TestRunResult?, bool, List<TestNode>?)>((new TestRunResult(false, "crashed"), false, nodes));
            }

            var active = ActiveMutant();
            var failed = new List<string>();
            foreach (var node in nodes)
            {
                var before = _ranInThisHost.GetValueOrDefault(node.Uid);
                _ranInThisHost[node.Uid] = before + 1;
                if (_fails(node.Uid, active, before))
                {
                    failed.Add(node.Uid);
                }
            }

            var result = new TestRunResult([], new TestIdentifierList(nodes.Select(n => n.Uid)), new TestIdentifierList(failed),
                TestIdentifierList.NoTest(), string.Empty, [], TimeSpan.Zero);
            return Task.FromResult<(TestRunResult?, bool, List<TestNode>?)>((result, false, nodes));
        }

        private int ActiveMutant()
        {
            using var stream = new FileStream(MutantFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new BinaryReader(stream);
            return reader.ReadInt32();
        }
    }
}
