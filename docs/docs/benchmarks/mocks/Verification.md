---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 287.13 ns | 5.741 ns | 9.433 ns | 1512 B |
| Imposter | 175.87 ns | 3.445 ns | 4.479 ns | 1096 B |
| Mockolate | 118.74 ns | 2.269 ns | 2.522 ns | 712 B |
| Moq | 110,491.76 ns | 1,584.347 ns | 1,482.000 ns | 24324 B |
| NSubstitute | 3,718.78 ns | 73.360 ns | 102.840 ns | 10024 B |
| FakeItEasy | 3,721.28 ns | 47.833 ns | 42.403 ns | 10506 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 132591
  bar [287.13, 175.87, 118.74, 110491.76, 3718.78, 3721.28]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 36.30 ns | 0.706 ns | 0.813 ns | 360 B |
| Imposter | 93.01 ns | 1.849 ns | 2.201 ns | 616 B |
| Mockolate | 45.61 ns | 1.057 ns | 3.117 ns | 368 B |
| Moq | 27,617.16 ns | 481.301 ns | 450.209 ns | 6919 B |
| NSubstitute | 2,142.35 ns | 41.740 ns | 40.994 ns | 7056 B |
| FakeItEasy | 1,866.43 ns | 36.511 ns | 48.742 ns | 5105 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification (Never) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 33141
  bar [36.3, 93.01, 45.61, 27617.16, 2142.35, 1866.43]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 501.91 ns | 9.163 ns | 8.122 ns | 2528 B |
| Imposter | 344.79 ns | 6.888 ns | 10.926 ns | 2288 B |
| Mockolate | 242.09 ns | 4.782 ns | 8.500 ns | 1360 B |
| Moq | 146,246.84 ns | 2,757.501 ns | 2,444.453 ns | 35113 B |
| NSubstitute | 6,510.42 ns | 110.258 ns | 103.135 ns | 16745 B |
| FakeItEasy | 6,487.96 ns | 62.085 ns | 48.472 ns | 18783 B |

```mermaid
%%{init: {
  'theme':'base',
  'themeVariables': {
    'primaryColor': '#2563eb',
    'primaryTextColor': '#1f2937',
    'primaryBorderColor': '#1e40af',
    'lineColor': '#6b7280',
    'secondaryColor': '#7c3aed',
    'tertiaryColor': '#dc2626',
    'background': '#ffffff',
    'pie1': '#2563eb',
    'pie2': '#7c3aed',
    'pie3': '#dc2626',
    'pie4': '#f59e0b',
    'pie5': '#10b981',
    'pie6': '#06b6d4',
    'pie7': '#ec4899',
    'pie8': '#6366f1'
  }
}}%%
xychart-beta
  title "Verification (Multiple) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 175497
  bar [501.91, 344.79, 242.09, 146246.84, 6510.42, 6487.96]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-02T02:27:12.716Z*
