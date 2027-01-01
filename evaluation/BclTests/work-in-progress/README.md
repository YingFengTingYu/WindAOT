# Official BCL project staging (work in progress)

Scope: Linux x64 only. Project evaluation found 262 Linux test candidates. No full-suite pass is claimed.

Run upstream MSBuild projects with original test sources and xUnit assertions; apply offline-docs-bootstrap.py only when the documentation package is unavailable (the switch affects the documentation package download only, not test or product code). support-projects.py resolves evaluated project references and builds their target frameworks separately. The queue distinguishes reference timeouts and native outcomes, and attempts a prebuilt runtime export matching the same exporter/configuration.

These adaptations are under validation. Verified source fixes are integrated separately into main (e0f4b3e); experimental harness changes remain here until validated.
