---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-20** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 259.02 ns | 4.567 ns | 4.485 ns | 1512 B |
| Imposter | 164.48 ns | 1.790 ns | 1.675 ns | 1096 B |
| Mockolate | 110.09 ns | 2.155 ns | 1.911 ns | 728 B |
| Moq | 42,164.09 ns | 691.331 ns | 796.138 ns | 24328 B |
| NSubstitute | 3,408.04 ns | 62.608 ns | 85.699 ns | 10024 B |
| FakeItEasy | 3,305.22 ns | 64.729 ns | 86.412 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 50597
  bar [259.02, 164.48, 110.09, 42164.09, 3408.04, 3305.22]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 31.43 ns | 0.479 ns | 0.400 ns | 360 B |
| Imposter | 82.32 ns | 0.742 ns | 0.619 ns | 616 B |
| Mockolate | 40.76 ns | 0.429 ns | 0.359 ns | 384 B |
| Moq | 11,215.96 ns | 222.667 ns | 346.666 ns | 6920 B |
| NSubstitute | 1,954.22 ns | 38.816 ns | 54.415 ns | 7056 B |
| FakeItEasy | 1,752.12 ns | 28.464 ns | 26.625 ns | 5218 B |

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
  y-axis "Time (ns)" 0 --> 13460
  bar [31.43, 82.32, 40.76, 11215.96, 1954.22, 1752.12]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 465.07 ns | 6.628 ns | 6.806 ns | 2528 B |
| Imposter | 338.72 ns | 4.651 ns | 4.351 ns | 2288 B |
| Mockolate | 230.00 ns | 3.491 ns | 2.915 ns | 1376 B |
| Moq | 62,184.23 ns | 1,234.367 ns | 1,809.320 ns | 34897 B |
| NSubstitute | 6,200.69 ns | 122.620 ns | 114.699 ns | 16633 B |
| FakeItEasy | 5,949.42 ns | 34.331 ns | 30.434 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 74622
  bar [465.07, 338.72, 230, 62184.23, 6200.69, 5949.42]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-20T02:49:41.584Z*
