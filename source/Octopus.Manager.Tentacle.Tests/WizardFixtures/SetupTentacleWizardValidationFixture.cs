using System;
using FluentAssertions;
using NUnit.Framework;
using Octopus.Client.Model;
using Octopus.Manager.Tentacle.TentacleConfiguration.SetupWizard;
using Octopus.Manager.Tentacle.Tests.Builders;

namespace Octopus.Manager.Tentacle.Tests.WizardFixtures
{
    public class SetupTentacleWizardValidationFixture
    {
        [Test]
        public void ActiveRuleSetIsValidatedAndOtherRuleSetsAreNot()
        {
            var model = new SetupTentacleWizardModelBuilder().Build();
            model.CommunicationStyle = CommunicationStyle.TentaclePassive;
            model.OctopusThumbprint = "";

            model.PushRuleSet("TentaclePassive");

            model.IsValid.Should().BeFalse();
            model[nameof(model.OctopusThumbprint)].Should().Be("Please paste your Octopus Server certificate thumbprint");
            // The default "https://" server URL fails the TentacleActive rule set, which isn't active.
            model[nameof(model.OctopusServerUrl)].Should().BeNull();

            model.OctopusThumbprint = "0123456789ABCDEF0123456789ABCDEF01234567";

            model.IsValid.Should().BeTrue();
            model[nameof(model.OctopusThumbprint)].Should().BeNull();
        }

        [Test]
        public void EmptyApiKeyReportsOnlyTheFirstFailure()
        {
            var model = new SetupTentacleWizardModelBuilder().Build();
            model.CommunicationStyle = CommunicationStyle.TentacleActive;
            model.AuthMode = AuthMode.APIKey;
            model.ApiKey = "";

            model.PushRuleSet("TentacleActive");

            // Without the cascade, the "doesn't start with API-" message would be appended too.
            model[nameof(model.ApiKey)].Should().Be("Please enter your API key");
        }
    }
}
