---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-11-30** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 430.70 ns | 2.420 ns | 2.145 ns | 1512 B |
| Imposter | 250.68 ns | 2.812 ns | 2.630 ns | 1096 B |
| Mockolate | 185.66 ns | 1.227 ns | 1.025 ns | 712 B |
| Moq | 365,987.41 ns | 3,867.808 ns | 3,617.950 ns | 24300 B |
| NSubstitute | 6,982.22 ns | 64.598 ns | 57.264 ns | 10024 B |
| FakeItEasy | 6,891.33 ns | 41.743 ns | 39.046 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 439185
  bar [430.7, 250.68, 185.66, 365987.41, 6982.22, 6891.33]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 50.99 ns | 0.706 ns | 0.626 ns | 360 B |
| Imposter | 126.47 ns | 2.058 ns | 1.824 ns | 616 B |
| Mockolate | 71.18 ns | 1.339 ns | 1.315 ns | 368 B |
| Moq | 93,567.52 ns | 346.495 ns | 324.112 ns | 6917 B |
| NSubstitute | 3,669.66 ns | 35.203 ns | 31.207 ns | 7056 B |
| FakeItEasy | 3,292.43 ns | 14.455 ns | 12.814 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 112282
  bar [50.99, 126.47, 71.18, 93567.52, 3669.66, 3292.43]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 800.88 ns | 8.478 ns | 7.931 ns | 2528 B |
| Imposter | 533.04 ns | 9.572 ns | 8.486 ns | 2288 B |
| Mockolate | 413.91 ns | 2.773 ns | 2.458 ns | 1360 B |
| Moq | 500,499.65 ns | 2,855.673 ns | 2,531.480 ns | 34890 B |
| NSubstitute | 12,835.92 ns | 89.848 ns | 75.027 ns | 16633 B |
| FakeItEasy | 12,149.30 ns | 72.642 ns | 64.395 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 600600
  bar [800.88, 533.04, 413.91, 500499.65, 12835.92, 12149.3]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-11-30T02:22:51.412Z*
