// The store suites keep state between their steps and DefaultTestConns caches in a static dictionary; run them one
// at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
