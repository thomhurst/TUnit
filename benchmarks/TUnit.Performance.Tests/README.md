# TUnit Performance Benchmarks

These microbenchmarks compare reflection with precomputed metadata and delegates. They simulate discovery and execution without running the TUnit engine.

## Benchmark Categories

### 1. Test Discovery Benchmarks

- Compares reflection-based test discovery vs pre-compiled metadata
- Measures filtering performance
- Tests category-based discovery

### 2. Test Execution Benchmarks

- Synchronous test execution
- Asynchronous test execution
- Parameterized test execution
- Test instance creation
- Full test lifecycle with hooks

### 3. Data Source Benchmarks

- Property data source access
- Method data source invocation
- Async data source handling
- Complex data expansion
- Tuple conversion performance

## Running the Benchmarks

Use the .NET 11 SDK. By default BenchmarkDotNet runs both .NET 11 and Native AOT jobs.

### Standard .NET Runtime

```bash
cd benchmarks/TUnit.Performance.Tests
dotnet run -c Release -- --runtimes net11.0
```

### Native AOT Comparison

Native AOT needs a platform toolchain: the Visual Studio "Desktop development with C++" workload on Windows, the Xcode Command Line Tools on macOS, and `clang` plus the zlib development package on Linux. See the [.NET Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites).

```bash
# BenchmarkDotNet publishes the benchmark executable for the current platform.
dotnet run -c Release -- --runtimes nativeaot11.0
```

### Run Specific Benchmarks

```bash
# Run only discovery benchmarks
dotnet run -c Release -- --filter '*Discovery*'

# Run only execution benchmarks
dotnet run -c Release -- --filter '*Execution*'

# Run only data source benchmarks
dotnet run -c Release -- --filter '*DataSource*'
```

## Interpreting Results

The benchmarks will output:

- **Mean**: Average execution time
- **Error**: Half of 99.9% confidence interval
- **StdDev**: Standard deviation of all measurements
- **Gen0/1/2**: Number of garbage collections
- **Allocated**: Memory allocated per operation

Lower numbers are better for all metrics.

Compare results on the same machine and runtime. The discovery baseline scans a representative class 1,000 times. Each scan discovers three test methods and reads their parameters and categories. The delegate benchmark enumerates the same 3,000 precomputed entries.
