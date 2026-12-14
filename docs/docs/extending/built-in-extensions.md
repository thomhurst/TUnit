# Extensions

As TUnit is built on top of Microsoft.Testing.Platform, it can tap into generic testing extension packages.

## Built-In Extensions

The following extensions are **automatically included** when you install the **TUnit** meta package:

- **Code Coverage** - via `Microsoft.Testing.Extensions.CodeCoverage`
- **TRX Test Reports** - via `Microsoft.Testing.Extensions.TrxReport`

:::tip Opting Out of Built-In Extensions
If you don't want these extensions, you can reference `TUnit.Engine` and `TUnit.Assertions` packages separately instead of the `TUnit` meta package.

```xml
<!-- Instead of the TUnit meta package -->
<PackageReference Include="TUnit.Engine" Version="x.x.x" />
<PackageReference Include="TUnit.Assertions" Version="x.x.x" />
```
:::

### Code Coverage

Code coverage is provided via `Microsoft.Testing.Extensions.CodeCoverage`, included automatically with the TUnit package.

See the [Code Coverage](code-coverage.md) page for usage, configuration, and CI/CD integration.

---

### TRX Test Reports

TRX reports are provided via the `Microsoft.Testing.Extensions.TrxReport` NuGet package.

**Included automatically with the TUnit package** - No manual installation needed.

#### Usage

Run your tests with the `--report-trx` flag:
```bash
# Generate TRX report
dotnet run --configuration Release --report-trx

# Specify output location
dotnet run --configuration Release --results-directory ./reports --report-trx --report-trx-filename testresults.trx
```

**More Resources:**
- [Microsoft's TRX Report Documentation](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-platform-extensions-test-reports)

---

## Optional Extensions

These extensions are **not** included with the TUnit package and must be installed manually if needed.

### Telemetry

Earlier versions of the TUnit metapackage included Microsoft's usage telemetry extension. To avoid waiting for it to send data at process exit, TUnit now leaves it out by default.

To continue sending usage metrics to Microsoft, add the extension to your test project. Choose a version compatible with your Microsoft.Testing.Platform version.

```bash
dotnet add package Microsoft.Testing.Extensions.Telemetry
```

#### Opting Out

If your project already includes the extension, you can disable it with an environment variable:

```bash
# Linux/macOS
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1

# Windows
set TESTINGPLATFORM_TELEMETRY_OPTOUT=1
```

Alternatively, you can use `DOTNET_CLI_TELEMETRY_OPTOUT=1` which also disables .NET SDK telemetry.

**More Resources:**
- [Microsoft.Testing.Platform Telemetry Documentation](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-telemetry)

---

### Crash Dump
Crash dump is an extension to help diagnose unexplained crashes, provided via the `Microsoft.Testing.Extensions.CrashDump` NuGet package.

[More information can be found here](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-platform-extensions-diagnostics)

### Hang Dump
Hang dump is an extension to help diagnose unexplained hanging in your test suite, provided via the `Microsoft.Testing.Extensions.HangDump` NuGet package.

[More information can be found here](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-platform-extensions-diagnostics)
