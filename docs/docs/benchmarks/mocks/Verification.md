---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-24** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 330.17 ns | 5.753 ns | 5.381 ns | 1512 B |
| Imposter | 226.16 ns | 2.284 ns | 2.137 ns | 1096 B |
| Mockolate | 149.10 ns | 1.690 ns | 1.580 ns | 728 B |
| Moq | 94,720.90 ns | 1,710.277 ns | 1,599.794 ns | 24324 B |
| NSubstitute | 4,947.21 ns | 50.758 ns | 39.629 ns | 10024 B |
| FakeItEasy | 4,924.12 ns | 97.831 ns | 181.336 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 113666
  bar [330.17, 226.16, 149.1, 94720.9, 4947.21, 4924.12]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 43.98 ns | 0.317 ns | 0.297 ns | 360 B |
| Imposter | 112.93 ns | 0.830 ns | 0.777 ns | 616 B |
| Mockolate | 57.52 ns | 0.190 ns | 0.169 ns | 384 B |
| Moq | 23,844.06 ns | 386.323 ns | 342.465 ns | 6919 B |
| NSubstitute | 2,931.36 ns | 56.674 ns | 75.658 ns | 7056 B |
| FakeItEasy | 2,719.97 ns | 52.919 ns | 60.941 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 28613
  bar [43.98, 112.93, 57.52, 23844.06, 2931.36, 2719.97]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 622.70 ns | 12.291 ns | 16.824 ns | 2528 B |
| Imposter | 488.47 ns | 9.764 ns | 11.623 ns | 2288 B |
| Mockolate | 338.76 ns | 4.501 ns | 4.211 ns | 1376 B |
| Moq | 142,015.38 ns | 2,244.818 ns | 2,099.804 ns | 34890 B |
| NSubstitute | 8,742.13 ns | 173.602 ns | 170.500 ns | 16633 B |
| FakeItEasy | 8,680.59 ns | 109.464 ns | 97.037 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 170419
  bar [622.7, 488.47, 338.76, 142015.38, 8742.13, 8680.59]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-24T02:20:00.069Z*
