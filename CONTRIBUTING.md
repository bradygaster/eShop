# Contributing to eShop

Thank you for your interest in contributing to eShop! We're excited to collaborate with you and see how together we can improve and evolve this sample application.

## Getting Started

If this is your first visit, a great way to begin is by tackling issues tagged as `"help wanted"` or `"good first issue"`. These are specially curated to help you get acquainted with the project and make a meaningful impact early on.

## Spot a Typo?

Typos and other small fixes are important to us -— no contribution is too small! If you spot something small, go ahead and open a Pull Request. For these types of contributions, there's no need to create a separate issue.

## Checking Documentation Changes

Every pull request runs the [Markdownlint workflow](.github/workflows/markdownlint.yml), including documentation-only changes. To run the same check locally, install [Node.js with npm](https://nodejs.org/) and `markdownlint-cli` if they are not already available:

```console
npm install --global markdownlint-cli
```

From the repository root, run:

```console
markdownlint --ignore '.dotnet/' '**/*.md'
```

The command uses the repository's [Markdownlint configuration](.markdownlint.json). Markdownlint checks Markdown formatting and same-document heading fragments (MD051), but does not verify linked-file existence, external URL availability, cross-file heading anchors, or executable examples. Verify those links and any documented commands or samples separately. For application setup and tests, see [Getting Started](README.md#getting-started) and the [test guide](tests/README.md).

## Have a Suggestion?

If you have a suggestion on how to enhance eShop, please open an issue with the following details:
- A clear title and description of the suggestion
- Any relevant examples or mockups
- Indicate whether you're interested in implementing the feature yourself

We'll review your suggestion and have a discussion about its potential inclusion in the project.

## Contribution Principles

When considering contributions, we're guided by several principles that align with the project's vision:

- **Best Practices**: We want this sample to be canonical and reflect the best practices in the industry and in .NET.

- **Selectivity in Tools and Libraries**: There is a rich ecosystem of tools, projects, and libraries out there, and we cannot use all of them in this sample. We would like this repo to reflect the use of a realistic set of technologies, not to be a showcase or example of every possible thing it could use.

- **Architectural Integrity**: We welcome refactoring and architectural improvements, provided they're justified. Large-scale changes should come with a clear rationale, such as significant enhancements to the application's design or performance.

- **Enhancing Reliability and Scalability**: We welcome contributions that improve the application's reliability and scalability. These could include updates to error handling, redundancy mechanisms, data access, and any other changes that help eShop operate more robustly under load. We'd love to see relevant test scenarios or metrics for these contributions.

- **Performance Enhancements**: If you're looking to speed up eShop, we're all for it! Please include benchmark comparisons to demonstrate the improvements. Performance improvements that make the code less readable or canonical may have more scrutiny applied.

## Code of Conduct

To ensure a welcoming and positive environment for everyone, please adhere to our Code of Conduct. Respectful collaboration is key to a successful project.
