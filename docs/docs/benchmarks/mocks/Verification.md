---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-23** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 468.06 ns | 2.300 ns | 1.796 ns | 1512 B |
| Imposter | 289.32 ns | 5.669 ns | 5.303 ns | 1096 B |
| Mockolate | 206.63 ns | 2.447 ns | 2.289 ns | 728 B |
| Moq | 215,975.54 ns | 943.150 ns | 882.224 ns | 24316 B |
| NSubstitute | 7,069.29 ns | 73.003 ns | 68.287 ns | 10136 B |
| FakeItEasy | 7,337.18 ns | 57.130 ns | 53.440 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 259171
  bar [468.06, 289.32, 206.63, 215975.54, 7069.29, 7337.18]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 58.60 ns | 1.108 ns | 1.088 ns | 360 B |
| Imposter | 146.06 ns | 2.881 ns | 3.083 ns | 616 B |
| Mockolate | 78.15 ns | 1.389 ns | 1.486 ns | 384 B |
| Moq | 55,892.80 ns | 645.421 ns | 603.727 ns | 6917 B |
| NSubstitute | 3,937.71 ns | 32.901 ns | 30.776 ns | 7056 B |
| FakeItEasy | 3,641.46 ns | 47.381 ns | 42.002 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 67072
  bar [58.6, 146.06, 78.15, 55892.8, 3937.71, 3641.46]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 873.16 ns | 12.556 ns | 11.745 ns | 2528 B |
| Imposter | 610.19 ns | 12.003 ns | 13.342 ns | 2288 B |
| Mockolate | 488.00 ns | 4.915 ns | 4.357 ns | 1376 B |
| Moq | 308,426.01 ns | 2,131.568 ns | 1,889.580 ns | 34890 B |
| NSubstitute | 13,355.49 ns | 110.183 ns | 103.065 ns | 16745 B |
| FakeItEasy | 13,566.05 ns | 48.978 ns | 45.814 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 370112
  bar [873.16, 610.19, 488, 308426.01, 13355.49, 13566.05]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-23T02:21:15.608Z*
