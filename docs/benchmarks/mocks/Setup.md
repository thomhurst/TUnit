# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

Last Updated

This benchmark was automatically generated on **2026-12-07** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100

## 📊 Results[​](#-results "Direct link to 📊 Results")

Mock behavior configuration (returns, matchers):

| Library         | Mean         | Error       | StdDev      | Allocated |
| --------------- | ------------ | ----------- | ----------- | --------- |
| **TUnit.Mocks** | 239.3 ns     | 2.30 ns     | 2.04 ns     | 1264 B    |
| Imposter        | 294.1 ns     | 5.73 ns     | 7.25 ns     | 1360 B    |
| Mockolate       | 166.7 ns     | 1.20 ns     | 1.12 ns     | 608 B     |
| Moq             | 460,668.2 ns | 5,702.67 ns | 5,334.28 ns | 29209 B   |
| NSubstitute     | 5,974.8 ns   | 43.18 ns    | 40.39 ns    | 9184 B    |
| FakeItEasy      | 7,473.7 ns   | 40.74 ns    | 38.10 ns    | 10386 B   |

<!-- -->

***

### Multiple[​](#multiple "Direct link to Multiple")

| Library         | Mean         | Error     | StdDev    | Allocated |
| --------------- | ------------ | --------- | --------- | --------- |
| **TUnit.Mocks** | 427.1 ns     | 8.45 ns   | 8.68 ns   | 2032 B    |
| Imposter        | 525.0 ns     | 5.88 ns   | 5.50 ns   | 2536 B    |
| Mockolate       | 282.9 ns     | 3.38 ns   | 3.16 ns   | 1032 B    |
| Moq             | 115,935.9 ns | 528.33 ns | 468.35 ns | 16386 B   |
| NSubstitute     | 12,237.0 ns  | 101.81 ns | 95.23 ns  | 20652 B   |
| FakeItEasy      | 7,225.5 ns   | 72.56 ns  | 67.88 ns  | 11637 B   |

<!-- -->

## 🎯 Key Insights[​](#-key-insights "Direct link to 🎯 Key Insights")

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

***

Methodology

View the [mock benchmarks overview](/docs/benchmarks/mocks/.md) for methodology details and environment information.

*Last generated: 2026-12-07T02:22:06.601Z*
