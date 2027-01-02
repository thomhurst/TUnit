# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.61 ns    | 0.548 ns  | 0.586 ns  | 216 B     |
| Imposter        | 75.21 ns    | 1.355 ns  | 1.267 ns  | 360 B     |
| Mockolate       | 16.80 ns    | 0.327 ns  | 0.364 ns  | 136 B     |
| Moq             | 1,253.62 ns | 17.119 ns | 15.176 ns | 2040 B    |
| NSubstitute     | 1,801.90 ns | 21.055 ns | 18.664 ns | 4984 B    |
| FakeItEasy      | 1,554.88 ns | 16.849 ns | 15.761 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 28.21 ns    | 0.545 ns  | 0.628 ns  | 216 B     |
| Imposter        | 113.77 ns   | 1.140 ns  | 1.010 ns  | 568 B     |
| Mockolate       | 17.21 ns    | 0.338 ns  | 0.474 ns  | 136 B     |
| Moq             | 1,259.60 ns | 6.821 ns  | 6.047 ns  | 1904 B    |
| NSubstitute     | 1,779.38 ns | 21.179 ns | 19.811 ns | 4984 B    |
| FakeItEasy      | 1,532.62 ns | 24.683 ns | 25.347 ns | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2027-01-02T02:20:32.413Z*
