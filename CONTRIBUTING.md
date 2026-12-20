# Contributing to the OpenDevelop add-ins

Thanks for helping to improve the OpenDevelop add-ins.

This repository holds optional add-ins that the OpenDevelop maintainers look after and release together. It is not a catalog
of every add-in. If you are not sure that your work belongs here, read [Where does your change
belong?](https://github.com/lextudio/OpenDevelop/blob/master/CONTRIBUTING.md#where-does-your-change-belong) first. It
compares this repository with OpenDevelop itself and with a repository of your own.

## Improving an existing add-in

- **Small fix:** open a pull request directly.
- **Larger change:** open an [issue](https://github.com/lextudio/OpenDevelop/issues/new/choose) first.
- **A missing extension point or a bug in the IDE:** report it there too.

This repository does not take issues. All issues, for the add-ins and for the IDE, are kept in
[lextudio/OpenDevelop](https://github.com/lextudio/OpenDevelop/issues).

## Proposing a new add-in

Open a "New add-in proposal" issue in [lextudio/OpenDevelop](https://github.com/lextudio/OpenDevelop/issues/new/choose)
and wait for an answer before you prepare a pull request. A new add-in must meet all
of these conditions:

- **MIT License.** Your own code is licensed under the MIT License. Other licenses are not accepted.
- **Third-party parts allow it.** Every library, icon or other asset that the add-in uses has a license that permits
  shipping it with an MIT add-in, and you name each one with its license. The add-in must not link to or load GPL code.
  A separate program that the add-in only talks to across a process boundary may have its own license, as the design
  hosts of the MAUI Designer do.
- **Useful to many OpenDevelop users,** and not better placed in the IDE itself.
- **Built on
  [`OpenDevelop.Extensibility`](https://github.com/lextudio/opendevelop-docs/blob/master/extensibility/README.md),** not on
  the AddIn-tree API inherited from SharpDevelop, which is deprecated in OpenDevelop 6.0.0.
- **Maintainable.** It builds with the scripts here, has at least a load test, and does not depend on a service or a tool
  that the maintainers cannot use.

**Approval is not guaranteed, even if all conditions are met.** Every accepted add-in has to be maintained and released
with the others, so some good proposals will be declined. You can still publish the add-in from your own repository, and
users can install it from the AddIn Manager in the same way. See
[Packaging and publishing](https://github.com/lextudio/opendevelop-docs/blob/master/extensibility/publishing.md).

The maintainers may also stop releasing an add-in that nobody maintains or uses any more.

### The pull request for an accepted add-in

1. Put the add-in in a folder of its own in the repository root, named after the add-in: the sources in `<AddIn>/src/` and
   its own test projects in `<AddIn>/tests/`. A single project sits directly in `src/` or `tests/`; several projects have a
   folder each.
2. Add a line to [addins.txt](addins.txt), which describes its own format. The maintainers decide when the add-in is
   released; until then its runner is `none`.
3. Add a row to the table in [README.md](README.md).
4. Add a test class with an `AddIn_IsLoaded` test to `tests/IntegrationTests`.

All add-ins share the version in `VERSION` and are released together, so do not give yours a version of its own.

## Building and testing

[README.md](README.md#build-and-pack) describes how to build and pack an add-in and how to run its integration tests. You
need an installed OpenDevelop, but not its source code. Every add-in is built on `OpenDevelop.Extensibility` and needs OpenDevelop 6.0.0 or
later.

## Pull requests

- Keep each pull request to one add-in and one change, and leave unrelated reformatting out.
- Explain what changes for the user and why, and link the issue if there is one.
- Pack the add-in, run its tests, and list the commands and results in the description. Mention the platforms that you
  could not test.
- AI tools are welcome. Say that you used one, and submit only code that you understand and have tested yourself.

## License

By submitting a pull request, you confirm that you have the right to contribute its content and agree to license it under
the [MIT License](LICENSE). No separate agreement is needed.
