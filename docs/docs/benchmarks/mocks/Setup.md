---
title: "Mock Benchmark: Setup"
description: "Mock behavior configuration (returns, matchers) — TUnit.Mocks vs Imposter vs Mockolate vs Moq vs NSubstitute vs FakeItEasy"
sidebar_position: 6
---

# Setup Benchmark

> Mock behavior configuration (returns, matchers) — comparing **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries.

:::info Last Updated
This benchmark was automatically generated on **2026-12-21** from the latest CI run.

**Environment:** Ubuntu Latest • .NET SDK 11.0.101
:::

## 📊 Results

Mock behavior configuration (returns, matchers):

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 200.8 ns | 1.69 ns | 1.50 ns | 1264 B |
| Imposter | 260.7 ns | 1.42 ns | 1.25 ns | 1360 B |
| Mockolate | 134.7 ns | 0.91 ns | 0.81 ns | 608 B |
| Moq | 118,985.8 ns | 1,132.22 ns | 945.46 ns | 29337 B |
| NSubstitute | 4,649.8 ns | 91.95 ns | 86.01 ns | 9184 B |
| FakeItEasy | 5,503.2 ns | 79.58 ns | 66.45 ns | 10506 B |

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
  title "Setup Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 142783
  bar [200.8, 260.7, 134.7, 118985.8, 4649.8, 5503.2]
```

---

### Multiple

| Library | Mean | Error | StdDev | Allocated |
|---------|------|-------|--------|-----------|
| **TUnit.Mocks** | 378.6 ns | 7.49 ns | 7.36 ns | 2032 B |
| Imposter | 482.1 ns | 9.41 ns | 10.83 ns | 2536 B |
| Mockolate | 231.3 ns | 3.87 ns | 3.62 ns | 1032 B |
| Moq | 34,653.6 ns | 176.86 ns | 165.43 ns | 16273 B |
| NSubstitute | 9,369.4 ns | 174.38 ns | 171.27 ns | 20819 B |
| FakeItEasy | 5,516.2 ns | 107.78 ns | 140.15 ns | 11637 B |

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
  title "Setup (Multiple) Performance Comparison"
  x-axis ["TUnit.Mocks", "Imposter", "Mockolate", "Moq", "NSubstitute", "FakeItEasy"]
  y-axis "Time (ns)" 0 --> 41585
  bar [378.6, 482.1, 231.3, 34653.6, 9369.4, 5516.2]
```

## 🎯 Key Insights

This benchmark compares **TUnit.Mocks** (source-generated) against other source-generated and runtime proxy-based mocking libraries for mock behavior configuration (returns, matchers).

---

:::note Methodology
View the [mock benchmarks overview](/docs/benchmarks/mocks) for methodology details and environment information.
:::

*Last generated: 2026-12-21T02:21:43.398Z*
