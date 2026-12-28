import AssertionDemo from '@site/src/components/AssertionDemo';

# TUnit for .NET

TUnit is a testing framework for C# built on Microsoft.Testing.Platform. It discovers tests at compile time and runs them in parallel by default. Use it for individual methods, HTTP endpoints, or entire distributed applications.

[Install TUnit](getting-started/installation.md) or [compare test frameworks](comparison/framework-differences.md).

## Try an assertion

A TUnit assertion runs when you await it. This example shows the diagnostic you get if you forget. Select **Add await** to see the fix.

<AssertionDemo />

Learn more about [awaiting assertions](assertions/awaiting.md) and [writing your first test](getting-started/writing-your-first-test.md).

:::performance
TUnit is designed for speed. Through source generation and compile-time optimizations, TUnit significantly outperforms traditional testing frameworks. See the [performance benchmarks](/docs/benchmarks) for real-world speed comparisons.
:::

## Explore the docs {#whats-in-these-docs}

- **[Getting Started](getting-started/installation.md)** — Install TUnit, write your first test, and run it
- **[Writing Tests](writing-tests/things-to-know.md)** — Test data, lifecycle hooks, dependency injection, parallelism, and mocking
- **[Assertions](assertions/getting-started.md)** — Fluent assertion syntax for values, collections, strings, exceptions, and more
- **[Running Tests](execution/test-filters.md)** — Filters, timeouts, retries, CI/CD reporting, and AOT
- **[Integrations](examples/aspnet.md)** — ASP.NET Core, Aspire, Playwright, and other integration examples
- **[Extending TUnit](extending/extension-points.md)** — Custom data sources, formatters, and event subscribers
- **[Comparing Frameworks](comparison/framework-differences.md)** — Feature comparisons with xUnit, NUnit, and MSTest
- **[Migration](migration/xunit.md)** — Step-by-step guides for switching from xUnit, NUnit, or MSTest

## Install the agent skill

Install the **TUnit agent skill** to help your coding agent write, migrate, and troubleshoot TUnit tests. It fetches only the relevant Markdown pages from this documentation site, so detailed API guidance and examples stay up to date without loading the entire documentation into your agent's context. Network access is required to fetch those pages.

With a GitHub CLI version that supports [`gh skill`](https://cli.github.com/manual/gh_skill), preview the skill and install it:

```sh
gh skill preview thomhurst/TUnit tunit
gh skill install thomhurst/TUnit tunit
```

Use `--agent` and `--scope` to choose the installation target. Installation defaults to the latest release; until a release includes the skill, append `@main` to `tunit` in both commands to use the default branch. See the [installation options](https://cli.github.com/manual/gh_skill_install).
