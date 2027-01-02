---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2027-01-02** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 448.84 ns | 8.833 ns | 10.172 ns | 1512 B |
| Imposter | 279.18 ns | 5.484 ns | 8.538 ns | 1096 B |
| Mockolate | 203.03 ns | 3.900 ns | 4.173 ns | 728 B |
| Moq | 206,440.38 ns | 2,535.492 ns | 2,247.648 ns | 24568 B |
| NSubstitute | 7,805.82 ns | 90.608 ns | 84.755 ns | 10024 B |
| FakeItEasy | 6,960.00 ns | 119.403 ns | 111.690 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 247729
  bar [448.84, 279.18, 203.03, 206440.38, 7805.82, 6960]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 54.32 ns | 1.073 ns | 1.054 ns | 360 B |
| Imposter | 135.85 ns | 2.692 ns | 3.404 ns | 616 B |
| Mockolate | 72.32 ns | 1.391 ns | 1.367 ns | 384 B |
| Moq | 54,318.35 ns | 796.598 ns | 745.138 ns | 7061 B |
| NSubstitute | 3,856.54 ns | 40.302 ns | 37.698 ns | 7056 B |
| FakeItEasy | 3,461.97 ns | 40.593 ns | 37.971 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 65183
  bar [54.32, 135.85, 72.32, 54318.35, 3856.54, 3461.97]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 866.34 ns | 14.372 ns | 12.740 ns | 2528 B |
| Imposter | 594.54 ns | 11.728 ns | 15.656 ns | 2288 B |
| Mockolate | 458.00 ns | 6.706 ns | 6.273 ns | 1376 B |
| Moq | 303,772.64 ns | 2,973.775 ns | 2,781.671 ns | 34970 B |
| NSubstitute | 12,557.42 ns | 122.252 ns | 114.354 ns | 16633 B |
| FakeItEasy | 13,019.51 ns | 96.946 ns | 90.684 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 364528
  bar [866.34, 594.54, 458, 303772.64, 12557.42, 13019.51]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2027-01-02T02:20:32.413Z*
