# AGENTS.md

Rules for an AI coding agent that works on Sleezer, and for the person who runs it. Code written by hand follows the
same rules. Where a change goes and how it is reviewed is in [CONTRIBUTING.md](CONTRIBUTING.md).

Sleezer is a plugin for Lidarr, written in C# for .NET 8. Lidarr's source is a git submodule at `ext/Lidarr`. The
plugin holds other people's account tokens for music services.

## The pull request goes to `main`

- `main` is the only branch. Start your branch from it, and open the pull request against it.

## Before you write

- Read the code you are going to change, and the code that calls it.
- Get the submodule first: `git clone --recurse-submodules`, or `git submodule update --init --recursive` in a clone
  that you have.
- Do not write a Lidarr class or method from memory: find it in `ext/Lidarr`. For a library or an outside API, read
  its documentation for the version that the project file pins.
- Read the rules for the files you change in [.coderabbit.yaml](.coderabbit.yaml), under `path_instructions`. The
  review of your pull request applies them.
- Make one change. Leave the code that the change does not need as it is: no reformatting, no renaming, no tidying.
- Keep a pull request under about 400 changed lines. Split a larger change into pull requests that each work alone.

## Comments

Add a comment only where a reader would otherwise make a mistake.

- A comment is one or two lines. A docstring is one line.
- It warns about a trap, or it points to related code. It does not say what the next line does, why you chose this
  way, or what the code was before.
- No banners, no section dividers, no `TODO`.
- A longer reason goes in the pull request text, not in the code.

```csharp
// Bad: it says what the code says
// Loop over the tracks and download each one

// Good: it warns about a trap
// The token goes in a header: a URL ends up in the log
```

A comment, help text, label or test name that does not match the code is a bug. Check each one that you add or change.

## Code

`.coderabbit.yaml` has the rules for each path. The ones that most changes meet:

- A long-lived token (an ARL, an OAuth token, an API key) never goes into a URL, a query string, a log line or an
  exception message.
- StyleCop checks formatting, order, names and spacing when the project builds. Fix what it reports.
- A new `PackageReference` is also added to `InputAssemblies`. Without that, the package is missing when the plugin
  runs.
- Write the code yourself. Do not copy code from another project.

## Tests

- A change to what the plugin does comes with a test. A bug fix comes with a test that fails without the fix.
- A test runs the plugin's real code and checks what a user would see: a file on disk, a result in Lidarr, a log line.
  It does not copy the code under test, and it does not put a stand-in in its place.
- Prove each new test: take your change out, see the test fail, put the change back.
- The tests are in `tests/Sleezer.Tests`. Some of them run ffmpeg.
- A stand-in is for the outside world only (a music service, the network), never for the code under test.

## Before you open the pull request

1. Build and run the tests. They need the .NET 8 SDK and ffmpeg:

   ```bash
   dotnet restore ./*.sln -p:NuGetAudit=false
   dotnet build ./*.sln -c Release -p:NuGetAudit=false -p:CI="true" -v:n
   dotnet test tests/Sleezer.Tests/Sleezer.Tests.csproj -c Release -p:NuGetAudit=false
   ```

2. Get a second review of the finished diff. Start a new session, or a second agent, that has not seen your work. Give
   it the diff, this file and `.coderabbit.yaml`. Do not give it your notes or your reasoning. Ask it for real
   failures only: an input or a state, and the wrong result that a user would see.

3. Reproduce each failure it reports, then fix it. If you leave one, say why in the pull request.

4. Read your whole diff once more. Take out debug output, every change that the pull request does not need, and every
   comment over two lines.

5. Fill in the pull request template.

## The pull request

- The title starts with `fix:`, `feat:`, `docs:`, `test:` or `ci:`, then says in plain words what a user gets. A pull
  request of one commit gives that commit the same subject. The release notes list it.
- The text says what changes and how you tested it, in a few lines.
- The commits and the text describe the change and nothing else: no tool signature, no `Co-authored-by` line for a
  tool, no link to a chat session.
