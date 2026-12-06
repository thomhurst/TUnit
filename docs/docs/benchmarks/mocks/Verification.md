---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-06** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 415.54 ns | 3.452 ns | 3.060 ns | 1512 B |
| Imposter | 258.84 ns | 3.174 ns | 2.651 ns | 1096 B |
| Mockolate | 192.79 ns | 1.924 ns | 1.705 ns | 728 B |
| Moq | 361,691.08 ns | 2,218.540 ns | 1,852.582 ns | 24300 B |
| NSubstitute | 6,891.74 ns | 47.701 ns | 42.285 ns | 10024 B |
| FakeItEasy | 6,881.97 ns | 52.748 ns | 49.340 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 434030
  bar [415.54, 258.84, 192.79, 361691.08, 6891.74, 6881.97]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 52.28 ns | 0.906 ns | 0.803 ns | 360 B |
| Imposter | 125.86 ns | 1.540 ns | 1.441 ns | 616 B |
| Mockolate | 68.04 ns | 0.844 ns | 0.748 ns | 384 B |
| Moq | 92,569.65 ns | 327.650 ns | 306.484 ns | 6917 B |
| NSubstitute | 3,684.28 ns | 19.610 ns | 17.384 ns | 7056 B |
| FakeItEasy | 3,457.82 ns | 30.932 ns | 28.934 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 111084
  bar [52.28, 125.86, 68.04, 92569.65, 3684.28, 3457.82]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 807.70 ns | 6.966 ns | 6.175 ns | 2528 B |
| Imposter | 537.52 ns | 4.874 ns | 3.805 ns | 2288 B |
| Mockolate | 443.08 ns | 5.739 ns | 5.088 ns | 1376 B |
| Moq | 499,996.25 ns | 3,387.230 ns | 3,168.417 ns | 35002 B |
| NSubstitute | 11,826.46 ns | 115.383 ns | 102.284 ns | 16633 B |
| FakeItEasy | 12,481.72 ns | 66.885 ns | 62.564 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 599996
  bar [807.7, 537.52, 443.08, 499996.25, 11826.46, 12481.72]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-06T02:21:14.180Z*
