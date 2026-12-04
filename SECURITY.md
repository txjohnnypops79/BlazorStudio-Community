# Security review and reporting

This is a local preview candidate. Production identity, tenant/record policies, approved component/provider review, storage protection and operational quotas are host responsibilities. The IDE executes trusted developer projects and must not be exposed as a public form server.

The Web IDE disables native project execution and the legacy in-process C#/JavaScript Run preview. Its local project storage is still shared by the server and has no per-user ownership model. Keep this host private; use the separate Designer/Forms libraries with real host authentication and company-level authorization for customer-facing applications.

Report a suspected vulnerability privately using GitHub's **Security → Report a vulnerability** option once the repository owner enables it. If that option is unavailable, contact the maintainer through an existing private channel. Share the affected version, a minimal reproduction and the impact. Include a safe contact method for follow-up.

The maintainer should confirm receipt privately, identify affected versions, and agree on a disclosure timeline with the reporter. Confirm fixes against a minimal reproduction before publishing any advisory. The owner still needs to enable and staff the disclosure channel before a public release. The current preview has no promised support period or response time.

See [architecture](ARCHITECTURE.md) and [build and distribution](docs/build.md) for the current boundaries.

Do not include real tenant submissions, connection strings, authentication tokens or production secrets in public bug reports or test artifacts. Reproduce with synthetic definitions and a disposable private data store.
