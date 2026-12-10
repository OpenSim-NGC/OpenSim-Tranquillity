/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System.Reflection;
using System.Runtime.ExceptionServices;

namespace OpenSim.Data.Tests
{
    /// <summary>Marks a step of a store suite (these were NUnit [Test]s). A step without it, e.g. one whose [Test]
    /// was commented out, is not run.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class DataStepAttribute : Attribute
    {
    }

    /// <summary>A stateful store suite: its steps (T001_... to T999_...) build on each other, in name order.</summary>
    public interface IDataSuite
    {
        /// <summary>Why the suite cannot run here (no database configured, or none reachable); null if it can.</summary>
        string SkipReason { get; }

        void Init();

        /// <summary>Throws what went wrong in <see cref="Init"/> setting the store up, if anything did.</summary>
        void CheckInit();

        void Cleanup();
    }

    /// <summary>
    /// The xUnit class fixture for one store suite. These suites were NUnit fixtures: one object for all the steps,
    /// set up once ([OneTimeSetUp]), the steps run in name order, torn down once ([OneTimeTearDown]). xUnit makes a
    /// new test class object for every test and does not order them, so the suite object lives here instead.
    /// </summary>
    public sealed class DataSuite<TSuite> : IDisposable where TSuite : class, IDataSuite, new()
    {
        public TSuite Suite { get; } = new TSuite();

        public DataSuite()
        {
            Suite.Init();
        }

        public void Dispose()
        {
            Suite.Cleanup();
        }

        /// <summary>The suite's steps, in the order they run.</summary>
        public static TheoryData<string> Steps()
        {
            TheoryData<string> steps = new TheoryData<string>();
            foreach (MethodInfo m in typeof(TSuite).GetMethods(BindingFlags.Public | BindingFlags.Instance)
                         .Where(m => m.IsDefined(typeof(DataStepAttribute)) && m.GetParameters().Length == 0)
                         .OrderBy(m => m.Name, StringComparer.Ordinal))
                steps.Add(m.Name);
            return steps;
        }

        public void Run(string step)
        {
            Assert.SkipWhen(Suite.SkipReason != null, Suite.SkipReason ?? string.Empty);
            Suite.CheckInit();
            try
            {
                typeof(TSuite).GetMethod(step, Type.EmptyTypes).Invoke(Suite, null);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }
    }

    /// <summary>
    /// Runs a store suite's steps as the rows of one theory. DisableDiscoveryEnumeration keeps the rows in order, in
    /// one test case, and each row is still reported on its own.
    /// </summary>
    public abstract class DataSuiteTests<TSuite> : IClassFixture<DataSuite<TSuite>> where TSuite : class, IDataSuite, new()
    {
        private readonly DataSuite<TSuite> m_suite;

        protected DataSuiteTests(DataSuite<TSuite> suite)
        {
            m_suite = suite;
        }

        public static TheoryData<string> Steps => DataSuite<TSuite>.Steps();

        [Theory(DisableDiscoveryEnumeration = true)]
        [MemberData(nameof(Steps))]
        public void Step(string name) => m_suite.Run(name);
    }
}
