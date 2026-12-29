# Build and verification guide

## Build
Without a Windows PC: push the repository to GitHub, open Actions, run "Build and test", then read the summary and the
`build-logs-and-test-results` artifact (details in docs/CI_GUIDE.md). On Windows with .NET 8:

    dotnet restore Meridian.sln
    dotnet build Meridian.sln -c Release
    dotnet test tests/Meridian.Tests -c Release

The first compile of this code is expected to be the first real check. Treat any error or failing test as an open defect.

## Manual checks on Windows (back up %LOCALAPPDATA%\Meridian first)
1. Start with existing data: it opens, cardholders and projects are intact (database moves to v3).
2. Add standard fields. Import an .xlsx and a .csv with a photo column; include a missing photo, a duplicate ID, a blank row
   and a bad date. Preview must show each; choose one photo by hand.
3. Use a portrait phone photo: it is upright in preview, designer, PNG, PDF and on paper.
4. Rename, move, remove and re-add a field; values stay.
5. Edit a cardholder, then switch record, close the window and sign out: each offers Save, Discard, Cancel.
6. Put text over the card edge and use a damaged picture: both appear as errors and block export.
7. Back up, then restore on a second Windows account; compare people and photos.
8. Open an older .meridian project, edit, save, reopen.
9. Check the import window in light and dark themes.
