// The tests set process-wide state (Util.FireAndForgetMethod, MainServer's HTTP servers), as the other region
// module test projects do, so they run one at a time. See Tests/OpenSim.Region.CoreModules.Tests/AssemblyInfo.cs.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
