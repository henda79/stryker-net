using Microsoft.Extensions.Logging;

namespace Stryker.TestRunner.MicrosoftTestPlatform;

/// <summary>What a run of a few tests said: the ones that failed, or that it could not be completed.</summary>
internal sealed record SubsetOutcome(IReadOnlyCollection<string> Failed, bool Inconclusive);

/// <summary>
/// Checks that the tests that failed on a mutant failed because of it.
/// </summary>
/// <remarks>
/// A test host is kept alive from one mutant to the next, so whatever a test leaves in a static outlives
/// its run. A test that caches the id of a row in a static, while its fixture makes a new database for
/// every run, passes the first time and fails every time after, whatever the mutant; a test that clashes
/// with others now and then fails on some mutant or other. Both read as kills.
/// So the tests that failed run again with the mutant, and then without it. A kill stands when one of them
/// fails with the mutant and passes without. Otherwise the host is replaced, and the mutant is judged by
/// every test that failed, in a fresh one, where nothing is left over.
/// </remarks>
internal sealed class KillVerifier
{
    /// <summary>How many of the failed tests are run again: a mutant that stops the application starting fails them all.</summary>
    internal const int SampleSize = 20;

    private readonly ILogger _logger;
    private readonly HashSet<string> _failWithoutMutant = [];
    private readonly HashSet<string> _passWithoutMutant = [];

    private readonly Func<string, string> _nameOf;

    /// <param name="nameOf">The name a person knows a test by, from its id.</param>
    public KillVerifier(ILogger logger, Func<string, string> nameOf)
    {
        _logger = logger;
        _nameOf = nameOf;
    }

    /// <summary>Returns the tests whose failure the mutant can be held to; empty when it killed none.</summary>
    /// <param name="run">Runs the given tests, with the mutant active or with none.</param>
    /// <param name="replaceHost">Discards the test host, so the next run starts a fresh one.</param>
    public async Task<IReadOnlyCollection<string>> VerifyAsync(
        int mutantId,
        IReadOnlyCollection<string> failed,
        Func<IReadOnlyCollection<string>, bool, Task<SubsetOutcome>> run,
        Func<Task> replaceHost)
    {
        // the tests known to pass without a mutant settle it soonest; those known to fail without one settle nothing
        var sample = failed.Where(t => !_failWithoutMutant.Contains(t)).OrderBy(t => _passWithoutMutant.Contains(t) ? 0 : 1).Take(SampleSize).ToList();
        if (sample.Count == 0)
        {
            return await JudgeInAFreshHostAsync(mutantId, failed, run, replaceHost).ConfigureAwait(false);
        }

        var again = await run(sample, true).ConfigureAwait(false);
        if (again.Inconclusive)
        {
            // the mutant hangs or crashes the host: no sign that the failures were not its own
            return failed;
        }

        if (again.Failed.Count > 0)
        {
            var without = await run(again.Failed, false).ConfigureAwait(false);
            if (!without.Inconclusive)
            {
                Remember(again.Failed, without.Failed);
                var confirmed = again.Failed.Except(without.Failed).ToHashSet();
                if (confirmed.Count > 0)
                {
                    return failed.Where(t => confirmed.Contains(t) || (!sample.Contains(t) && !_failWithoutMutant.Contains(t))).ToList();
                }
            }
        }

        return await JudgeInAFreshHostAsync(mutantId, failed, run, replaceHost).ConfigureAwait(false);
    }

    /// <summary>Every test that failed, not the sample: the one that did catch the mutant may be outside it.</summary>
    private async Task<IReadOnlyCollection<string>> JudgeInAFreshHostAsync(
        int mutantId,
        IReadOnlyCollection<string> failed,
        Func<IReadOnlyCollection<string>, bool, Task<SubsetOutcome>> run,
        Func<Task> replaceHost)
    {
        await replaceHost().ConfigureAwait(false);
        var fresh = await run(failed, true).ConfigureAwait(false);
        if (fresh.Inconclusive)
        {
            return failed;
        }

        if (fresh.Failed.Count == 0)
        {
            _logger.LogInformation(
                "Mutant {MutantId} is not killed by {Tests}: failed on it once, but passed with it in a fresh test host",
                mutantId, string.Join(" | ", failed.Take(3).Select(_nameOf)) + (failed.Count > 3 ? $" and {failed.Count - 3} more" : string.Empty));
        }

        return fresh.Failed;
    }

    private void Remember(IEnumerable<string> ran, IReadOnlyCollection<string> failed)
    {
        foreach (var test in ran)
        {
            if (failed.Contains(test))
            {
                _failWithoutMutant.Add(test);
                _passWithoutMutant.Remove(test);
            }
            else if (!_failWithoutMutant.Contains(test))
            {
                _passWithoutMutant.Add(test);
            }
        }
    }
}
