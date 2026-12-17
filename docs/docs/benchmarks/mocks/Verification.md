---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-17** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 328.05 ns | 6.521 ns | 6.405 ns | 1512 B |
| Imposter | 226.46 ns | 1.345 ns | 1.192 ns | 1096 B |
| Mockolate | 149.07 ns | 0.823 ns | 0.729 ns | 728 B |
| Moq | 92,954.51 ns | 1,838.115 ns | 2,257.370 ns | 24324 B |
| NSubstitute | 4,987.48 ns | 48.526 ns | 43.017 ns | 10024 B |
| FakeItEasy | 4,985.96 ns | 61.019 ns | 57.078 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 111546
  bar [328.05, 226.46, 149.07, 92954.51, 4987.48, 4985.96]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 44.01 ns | 0.288 ns | 0.240 ns | 360 B |
| Imposter | 112.86 ns | 0.528 ns | 0.468 ns | 616 B |
| Mockolate | 57.89 ns | 0.300 ns | 0.281 ns | 384 B |
| Moq | 24,121.13 ns | 448.484 ns | 419.512 ns | 6919 B |
| NSubstitute | 2,757.53 ns | 31.344 ns | 29.319 ns | 7056 B |
| FakeItEasy | 2,573.00 ns | 24.811 ns | 21.995 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 28946
  bar [44.01, 112.86, 57.89, 24121.13, 2757.53, 2573]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 607.01 ns | 3.992 ns | 3.539 ns | 2528 B |
| Imposter | 462.91 ns | 4.162 ns | 3.893 ns | 2288 B |
| Mockolate | 320.43 ns | 2.478 ns | 2.196 ns | 1376 B |
| Moq | 142,851.66 ns | 1,552.984 ns | 1,376.680 ns | 35001 B |
| NSubstitute | 8,705.70 ns | 83.061 ns | 77.695 ns | 16633 B |
| FakeItEasy | 9,120.08 ns | 115.441 ns | 102.336 ns | 18928 B |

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
  y-axis "Time (ns)" 0 --> 171422
  bar [607.01, 462.91, 320.43, 142851.66, 8705.7, 9120.08]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-17T02:19:17.479Z*
