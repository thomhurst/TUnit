---
title: "Mock Benchmark: MockCreation"
description: "Mock instance creation performance — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 5
---

# MockCreation Benchmark

> Mock instance creation performance — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-14** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock instance creation performance:

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 17.003 ns | 0.2566 ns | 0.2275 ns | 216 B |
| Imposter | 44.737 ns | 0.6791 ns | 0.6353 ns | 360 B |
| Mockolate | 9.926 ns | 0.1115 ns | 0.0931 ns | 136 B |
| Moq | 692.329 ns | 13.5862 ns | 15.6459 ns | 2040 B |
| NSubstitute | 925.762 ns | 10.1254 ns | 8.9759 ns | 4984 B |
| FakeItEasy | 816.161 ns | 15.9317 ns | 15.6470 ns | 2706 B |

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
  title "MockCreation Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 1111
  bar [17.003, 44.737, 9.926, 692.329, 925.762, 816.161]
```

---

### Repository

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 17.096 ns | 0.3061 ns | 0.2556 ns | 216 B |
| Imposter | 68.977 ns | 1.2900 ns | 1.1435 ns | 568 B |
| Mockolate | 10.247 ns | 0.1873 ns | 0.2687 ns | 136 B |
| Moq | 724.979 ns | 14.0715 ns | 13.1625 ns | 1904 B |
| NSubstitute | 992.133 ns | 15.1322 ns | 13.4143 ns | 4984 B |
| FakeItEasy | 853.396 ns | 17.0489 ns | 20.2955 ns | 2706 B |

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
  title "MockCreation (Repository) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 1191
  bar [17.096, 68.977, 10.247, 724.979, 992.133, 853.396]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock instance creation performance.

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-14T02:24:27.783Z*
