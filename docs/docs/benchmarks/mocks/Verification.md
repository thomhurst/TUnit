---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-11-29** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 321.44 ns | 1.701 ns | 1.508 ns | 1512 B |
| Imposter | 217.59 ns | 1.994 ns | 1.768 ns | 1096 B |
| Mockolate | 144.70 ns | 1.189 ns | 1.054 ns | 712 B |
| Moq | 208,354.11 ns | 1,740.232 ns | 1,627.814 ns | 24316 B |
| NSubstitute | 4,881.96 ns | 65.517 ns | 61.285 ns | 10024 B |
| FakeItEasy | 4,840.61 ns | 46.093 ns | 43.115 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 250025
  bar [321.44, 217.59, 144.7, 208354.11, 4881.96, 4840.61]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 42.56 ns | 0.180 ns | 0.160 ns | 360 B |
| Imposter | 107.69 ns | 0.293 ns | 0.274 ns | 616 B |
| Mockolate | 56.48 ns | 0.401 ns | 0.375 ns | 368 B |
| Moq | 52,440.11 ns | 358.188 ns | 317.524 ns | 6917 B |
| NSubstitute | 2,773.02 ns | 21.800 ns | 19.325 ns | 7056 B |
| FakeItEasy | 2,494.85 ns | 44.936 ns | 42.033 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 62929
  bar [42.56, 107.69, 56.48, 52440.11, 2773.02, 2494.85]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 646.89 ns | 5.253 ns | 4.913 ns | 2528 B |
| Imposter | 450.51 ns | 5.283 ns | 4.942 ns | 2288 B |
| Mockolate | 300.91 ns | 1.085 ns | 0.962 ns | 1360 B |
| Moq | 293,185.27 ns | 2,062.260 ns | 1,929.040 ns | 35115 B |
| NSubstitute | 8,624.74 ns | 61.136 ns | 57.186 ns | 16633 B |
| FakeItEasy | 8,824.13 ns | 47.651 ns | 42.241 ns | 18928 B |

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
  y-axis "Time (ns)" 0 --> 351823
  bar [646.89, 450.51, 300.91, 293185.27, 8624.74, 8824.13]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-11-29T02:20:26.215Z*
