# Claude Instructions — PortfolioWatch

This document is the primary source of truth for navigating, understanding, and modifying the PortfolioWatch codebase.

## 1. Environment & Workflow Preferences

- **Terminal**: Claude Code runs PowerShell on Windows. Use PowerShell syntax for commands. (Legacy note: prior instructions used Git Bash with forward slashes; adjust paths as needed.)
- **Validation Workflow**: After making code changes, ALWAYS perform the following steps:
    1. Run the build/publish script:
        ```powershell
        .\publish.ps1
        ```
    2. Launch the generated binary to verify the fix/feature:
        ```powershell
        & "C:/home/portfolio-watch/Releases/FrameworkDependent/PortfolioWatch.exe"
        ```

## 2. Feature Reference

For detailed breakdowns of specific features, refer to **[FEATURES.md](../FEATURES.md)**:
- **Stock Flags**: Logic for Earnings, News, Options, Insider, and RVOL flags.
- **Portfolio Logic**: How Market Value, Day Gain, and Totals are calculated.
- **Tab System**: Behavior of the multi-portfolio tab interface.
- **Tax Allocation**: How tax status is tracked and visualized.

## 3. Development Guidelines

- **MVVM Pattern**: Strictly adhere to MVVM.
    - **Code-Behind** (`.xaml.cs`) should be minimal (only pure UI logic like window dragging or specific event handling that binding can't cover).
- **Theming**: Use `DynamicResource` for colors (e.g., `{DynamicResource PrimaryTextBrush}`) to ensure compatibility with Light/Dark themes.
