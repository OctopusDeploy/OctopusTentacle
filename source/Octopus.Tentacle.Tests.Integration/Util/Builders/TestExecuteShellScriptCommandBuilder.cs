using System;
using Octopus.Tentacle.Client.Scripts.Models.Builders;
using Octopus.Tentacle.Contracts;

namespace Octopus.Tentacle.Tests.Integration.Util.Builders
{
    public class TestExecuteShellScriptCommandBuilder : ExecuteShellScriptCommandBuilder
    {
        public TestExecuteShellScriptCommandBuilder() : this(Guid.NewGuid().ToString())
        {
        }

        public TestExecuteShellScriptCommandBuilder(string taskId)
            : base(taskId, ScriptIsolationLevel.NoIsolation)
        {
            WithDurationStartScriptCanWaitForScriptToFinish(null);
        }
    }
}