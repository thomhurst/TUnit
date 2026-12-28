---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-28** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 531.97 ns | 3.926 ns | 3.672 ns | 1512 B |
| Imposter | 330.97 ns | 3.685 ns | 3.447 ns | 1096 B |
| Mockolate | 246.41 ns | 2.594 ns | 2.426 ns | 728 B |
| Moq | 90,257.22 ns | 922.320 ns | 862.739 ns | 24314 B |
| NSubstitute | 7,115.65 ns | 50.541 ns | 47.276 ns | 10024 B |
| FakeItEasy | 5,791.32 ns | 19.549 ns | 18.286 ns | 10501 B |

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
  y-axis "Time (ns)" 0 --> 108309
  bar [531.97, 330.97, 246.41, 90257.22, 7115.65, 5791.32]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 74.73 ns | 0.904 ns | 0.846 ns | 360 B |
| Imposter | 178.50 ns | 1.050 ns | 0.982 ns | 616 B |
| Mockolate | 95.42 ns | 1.493 ns | 1.396 ns | 384 B |
| Moq | 21,718.71 ns | 156.007 ns | 138.296 ns | 6914 B |
| NSubstitute | 3,683.68 ns | 37.878 ns | 35.431 ns | 7056 B |
| FakeItEasy | 2,896.53 ns | 13.105 ns | 11.617 ns | 5118 B |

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
  y-axis "Time (ns)" 0 --> 26063
  bar [74.73, 178.5, 95.42, 21718.71, 3683.68, 2896.53]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 947.16 ns | 2.565 ns | 2.274 ns | 2528 B |
| Imposter | 687.35 ns | 4.849 ns | 4.535 ns | 2288 B |
| Mockolate | 512.50 ns | 2.388 ns | 2.117 ns | 1376 B |
| Moq | 122,344.26 ns | 495.107 ns | 438.900 ns | 34882 B |
| NSubstitute | 11,890.53 ns | 81.888 ns | 76.598 ns | 16633 B |
| FakeItEasy | 10,231.40 ns | 32.361 ns | 27.023 ns | 18715 B |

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
  y-axis "Time (ns)" 0 --> 146814
  bar [947.16, 687.35, 512.5, 122344.26, 11890.53, 10231.4]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-28T02:21:14.960Z*
