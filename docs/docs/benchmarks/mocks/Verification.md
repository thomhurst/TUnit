---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-10** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 294.95 ns | 4.626 ns | 6.332 ns | 1512 B |
| Imposter | 178.52 ns | 3.273 ns | 3.062 ns | 1096 B |
| Mockolate | 126.84 ns | 2.512 ns | 5.131 ns | 728 B |
| Moq | 49,003.54 ns | 977.483 ns | 1,401.877 ns | 24328 B |
| NSubstitute | 3,800.29 ns | 42.665 ns | 37.822 ns | 10024 B |
| FakeItEasy | 3,917.33 ns | 34.140 ns | 28.508 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 58805
  bar [294.95, 178.52, 126.84, 49003.54, 3800.29, 3917.33]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 36.24 ns | 0.682 ns | 0.605 ns | 360 B |
| Imposter | 90.45 ns | 1.432 ns | 1.269 ns | 616 B |
| Mockolate | 45.59 ns | 0.877 ns | 1.109 ns | 384 B |
| Moq | 13,312.06 ns | 224.326 ns | 328.814 ns | 6920 B |
| NSubstitute | 2,108.20 ns | 38.229 ns | 48.347 ns | 7056 B |
| FakeItEasy | 1,891.20 ns | 20.010 ns | 16.709 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 15975
  bar [36.24, 90.45, 45.59, 13312.06, 2108.2, 1891.2]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 512.07 ns | 10.013 ns | 16.451 ns | 2528 B |
| Imposter | 373.48 ns | 6.010 ns | 5.327 ns | 2288 B |
| Mockolate | 246.23 ns | 3.702 ns | 3.463 ns | 1376 B |
| Moq | 67,158.98 ns | 1,284.552 ns | 1,319.141 ns | 35216 B |
| NSubstitute | 6,703.36 ns | 123.984 ns | 147.595 ns | 16633 B |
| FakeItEasy | 6,685.89 ns | 128.526 ns | 100.345 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 80591
  bar [512.07, 373.48, 246.23, 67158.98, 6703.36, 6685.89]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-10T02:24:46.224Z*
