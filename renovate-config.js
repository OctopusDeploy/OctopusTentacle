// Several parts of this config such as the excludeList, preCannedPrNotes and some packageRules have been duplicated from the Octopus Server renovate.config as they also apply to Tentacle
// https://github.com/OctopusDeploy/OctopusDeploy/blob/main/renovate-config.js

const excludeList = [
  'dotnet-sdk', // The dotnet SDK update is a non-trivial piece of work.
  'FluentAssertions', // FluentAssertions 8 and above introduced potential fees for developers
]

const preCannedPrNotes = {
  greenMeansGo: [
    'Green means go. Any issues in this PR should be caught as part of our tests and/or builds.',
  ],
}

module.exports = {
  timezone: 'Australia/Brisbane',
  requireConfig: 'optional',
  onboarding: false,
  ignoreDeps: excludeList,
  enabledManagers: ['nuget', 'github-actions'],

  // Full list of built-in presets: https://docs.renovatebot.com/presets-default/
  extends: [
    'config:recommended',
    'group:monorepos',
    'group:recommended',
    ':rebaseStalePrs',
    ':automergeRequireAllStatusChecks',
    // Renovate guesses whether to use semantic commit messages from the most recent commits, so it can flip between
    // styles. Tentacle doesn't use semantic commits.
    // https://docs.renovatebot.com/semantic-commits/
    ':semanticCommitsDisabled',
  ],

  // Give new releases time for problems to surface before we pick them up.
  // https://docs.renovatebot.com/configuration-options/#minimumreleaseage
  minimumReleaseAge: '2 days',

  // Renovate will create a new issue in the repository.
  // This issue has a "dashboard" where you can get an overview of the status of all updates.
  // https://docs.renovatebot.com/key-concepts/dashboard/
  dependencyDashboard: {
    enabled: true,
    title: 'Tentacle Dependency Dashboard',
  },

  platform: 'github',
  repositories: ['OctopusDeploy/OctopusTentacle'],
  reviewers: ['OctopusDeploy/team-executions-foundations'],
  labels: ['dependencies', 'Tentacle'],
  branchPrefix: 'renovate-dotnet/',

  // Limit the amount of PRs created
  prConcurrentLimit: 2,
  prHourlyLimit: 1,

  // If set to false, Renovate will upgrade dependencies to their latest release only. Renovate will not separate major or minor branches.
  // https://docs.renovatebot.com/configuration-options/#separatemajorminor
  separateMajorMinor: false,

  packageRules: [
    {
      // These packages use a custom fork of NuGet which we still rely on.
      groupName: 'NuGet Libraries',
      matchPackageNames: ['NuGet.Packaging'],
      enabled: false,
    },
    // GitHub Actions
    {
      // Renovate also regenerates .github/workflows/actions.lock for workflows the lockfile tracks.
      // https://docs.renovatebot.com/modules/manager/github-actions/
      matchManagers: ['github-actions'],
      prBodyNotes: [
        'This updates a GitHub Actions workflow. The required build checks run in TeamCity, not GitHub Actions, so a green build does not test this change.',
        'Run the updated workflow, or check its next scheduled run, before merging.',
        'If the workflow is listed in `.github/workflows/actions.lock`, check the lockfile changed with it.',
      ],
    },
    {
      // The vulnerability scanner stays on @main, so fixes to the scan reach every repository straight away.
      matchManagers: ['github-actions'],
      matchPackageNames: ['OctopusDeploy/GitRepositoryVulnerabilityScanner-Actions', 'OctopusDeploy/GitRepositoryVulnerabilityScanner-Actions/**'],
      enabled: false,
    },
    // Keep the rest of the packages in alphabetical order (of package name). However, non-greenMeansGo packages should be placed before greenMeansGo packages
    // Packages with an `automerge` label are safe to merge on a green build.
    // Non-greenMeansGo packages
    {
      matchPackageNames: ['Autofac'],
      prBodyNotes: [
        'Autofac is very important to Tentacle. We need to be careful upgrading this package.',
        'Review release notes to ensure there are no breaking changes.',
        'Octopus Server already uses Autofac 9.',
      ],
    },
    {
      matchPackageNames: ['FluentValidation'],
      // FluentValidation 12 only targets net8.0, and Octopus.Manager.Tentacle still builds for net48.
      allowedVersions: '<12',
      prBodyNotes: [
        'Only used by Tentacle Manager. Review release notes for breaking changes to the validators it uses.',
      ],
    },
    {
      groupName: 'MaterialDesignInXaml',
      matchPackageNames: ['MaterialDesignColors', 'MaterialDesignThemes'],
      prBodyNotes: [
        'Used by the Tentacle Manager WPF UI, which has no automated UI tests.',
        'Open Tentacle Manager and check its screens look and behave as before.',
      ],
    },
    {
      // MaterialDesignThemes 5 removed ComboBox classic mode, renamed theme brushes and replaced
      // MaterialDesignTheme.Defaults.xaml. Tentacle Manager's custom ComboBox template and styles are built on v4,
      // so stay on v4 until we decide to migrate them.
      matchPackageNames: ['MaterialDesignThemes'],
      allowedVersions: '<5',
    },
    {
      // MaterialDesignColors 3 shipped alongside MaterialDesignThemes 5. MaterialDesignThemes 4 depends on 2.x.
      matchPackageNames: ['MaterialDesignColors'],
      allowedVersions: '<3',
    },
    {
      // NLog.Targets.ConcurrentFile is the NLog 5 FileTarget, released in step with NLog and depending on the same version.
      groupName: 'NLog',
      matchPackageNames: ['NLog', 'NLog.Targets.ConcurrentFile'],
      prBodyNotes: [
        'NLog is Tentacle\'s production logger. Review release notes for changes to configuration, layouts and targets.',
        'Keep NLog and NLog.Targets.ConcurrentFile on the same version. Tentacle uses ConcurrentFile for concurrentWrites and rolling archive numbering.',
      ],
    },
    {
      // The NUnit adapter has to support the NUnit version we use, so update them together.
      groupName: 'NUnit',
      matchPackageNames: ['NUnit', 'NUnit3TestAdapter'],
      prBodyNotes: [
        'Used by every test project. Review release notes for breaking changes.',
        'Check that the number of tests run in the build has not dropped. An adapter problem can make tests silently go undiscovered.',
      ],
    },
    {
      matchPackageNames: ['Octopus.Client'],
      prBodyNotes: [
        'Tentacle uses Octopus.Client at run time to register with Octopus Server.',
        'Check that the registration tests pass and that Tentacle can still register with older versions of Octopus Server.',
      ],
    },
    // greenMeansGo packages
    {
      matchPackageNames: ['Assent'],
      // Assent dropped .NET Framework in v2 (https://github.com/droyad/Assent/pull/36), and Octopus.Tentacle.Tests
      // still builds for net48. Keep every project on the same version until net48 goes.
      allowedVersions: '<2',
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Used for approval tests.',
      ],
      addLabels: ['automerge'],
    },
    {
      groupName: 'dotnet supporting packages',
      // Microsoft ships these packages alongside the .NET runtime, but they are not part of the BCL itself.
      // They stay compatible with older runtimes (including net48), so we keep them up to date.
      matchPackageNames: ['Microsoft.Extensions.*', 'System.*'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'These packages ship alongside the .NET runtime and are updated with it, but they remain compatible with older runtimes.',
        'It is normal, for example, to see version 11 of these packages in a .NET 10 build.',
      ],
    },
    {
      matchPackageNames: ['Nsubstitute'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Used extensively throughout tests.',
      ],
      addLabels: ['automerge'],
    },
    {
      matchPackageNames: ['Octopus.1Password.Sdk', 'octopus.octoversion.tool'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Only used by the build. Any breaking changes are likely to be surfaced in the build chain.',
      ],
      addLabels: ['automerge'],
    },
    {
      matchPackageNames: ['Octopus.TestPortForwarder'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Only used by integration tests.',
      ],
      addLabels: ['automerge'],
    },
    {
      matchPackageNames: ['Polly'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Used extensively in the codebase. Any breaking changes are likely to be surfaced in the test suite.',
        'Octopus Server already uses Polly 8.',
      ],
    },
    {
      groupName: 'Serilog',
      matchPackageNames: ['/^Serilog/'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Only used by tests and the build. Tentacle uses NLog in production.',
      ],
      addLabels: ['automerge'],
    },
    {
      matchPackageNames: ['Microsoft.NET.Test.Sdk', 'TeamCity.VSTest.TestAdapter'],
      prBodyNotes: [
        ...preCannedPrNotes.greenMeansGo,
        'Only used by tests.',
      ],
      addLabels: ['automerge'],
    },
  ],
}
