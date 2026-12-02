# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock instance creation performance:

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 30.36 ns    | 0.592 ns  | 0.554 ns  | 216 B     |
| Imposter        | 69.50 ns    | 1.152 ns  | 1.078 ns  | 360 B     |
| Mockolate       | 15.76 ns    | 0.280 ns  | 0.288 ns  | 136 B     |
| Moq             | 1,330.03 ns | 19.570 ns | 18.306 ns | 2040 B    |
| NSubstitute     | 1,870.84 ns | 12.260 ns | 11.468 ns | 4984 B    |
| FakeItEasy      | 1,530.52 ns | 14.652 ns | 12.988 ns | 2706 B    |

<!-- -->

***

### Repository[​](#repository "Direct link to Repository")

| Library         | Mean        | Error     | StdDev    | Allocated |
| --------------- | ----------- | --------- | --------- | --------- |
| **TUnit.Mocks** | 27.32 ns    | 0.544 ns  | 0.967 ns  | 216 B     |
| Imposter        | 108.65 ns   | 1.500 ns  | 1.171 ns  | 568 B     |
| Mockolate       | 15.59 ns    | 0.215 ns  | 0.191 ns  | 136 B     |
| Moq             | 1,271.05 ns | 15.100 ns | 14.125 ns | 1904 B    |
| NSubstitute     | 1,780.56 ns | 18.140 ns | 16.081 ns | 4984 B    |
| FakeItEasy      | 1,512.48 ns | 9.202 ns  | 8.158 ns  | 2706 B    |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-02T02:27:12.716Z*
