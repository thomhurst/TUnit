---
title: "Mock Benchmark: Verification"
description: "Mock verification workflows, including creation, setup and invocation where applicable — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 7
---

# Verification Benchmark

> Mock verification workflows, including creation, setup and invocation where applicable — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-05** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.100
:::

## 📊 Results

Mock verification workflows, including creation, setup and invocation where applicable:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 438.12 ns | 2.091 ns | 1.956 ns | 1512 B |
| Imposter | 252.52 ns | 3.228 ns | 3.020 ns | 1096 B |
| Mockolate | 188.36 ns | 1.283 ns | 1.200 ns | 712 B |
| Moq | 371,990.51 ns | 1,907.204 ns | 1,784.000 ns | 24652 B |
| NSubstitute | 6,794.92 ns | 56.489 ns | 50.076 ns | 10024 B |
| FakeItEasy | 6,765.38 ns | 50.694 ns | 47.419 ns | 10506 B |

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
  y-axis "Time (ns)" 0 --> 446389
  bar [438.12, 252.52, 188.36, 371990.51, 6794.92, 6765.38]
```

---

### Never

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 52.51 ns | 0.703 ns | 0.657 ns | 360 B |
| Imposter | 125.52 ns | 1.176 ns | 0.982 ns | 616 B |
| Mockolate | 67.66 ns | 1.046 ns | 0.978 ns | 368 B |
| Moq | 93,319.44 ns | 763.250 ns | 713.944 ns | 6917 B |
| NSubstitute | 3,586.35 ns | 24.962 ns | 20.844 ns | 7056 B |
| FakeItEasy | 3,446.87 ns | 16.375 ns | 15.317 ns | 5105 B |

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
  y-axis "Time (ns)" 0 --> 111984
  bar [52.51, 125.52, 67.66, 93319.44, 3586.35, 3446.87]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 790.69 ns | 5.683 ns | 5.316 ns | 2528 B |
| Imposter | 531.03 ns | 6.954 ns | 6.505 ns | 2288 B |
| Mockolate | 402.72 ns | 2.193 ns | 2.052 ns | 1360 B |
| Moq | 499,279.68 ns | 3,498.102 ns | 3,100.976 ns | 34890 B |
| NSubstitute | 11,965.85 ns | 66.351 ns | 55.406 ns | 16633 B |
| FakeItEasy | 13,381.66 ns | 57.317 ns | 50.810 ns | 18703 B |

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
  y-axis "Time (ns)" 0 --> 599136
  bar [790.69, 531.03, 402.72, 499279.68, 11965.85, 13381.66]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock verification workflows, including creation, setup and invocation where applicable.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-05T02:21:06.912Z*
