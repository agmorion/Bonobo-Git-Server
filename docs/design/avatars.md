# User pictures (avatars)

Version 7.4.0.  Users can give themselves a picture, shown next to their name around the site and next to the commits they author.  Users without one get a coloured circle with their initials.

## Decisions

| Question | Decision |
|---|---|
| Who sets a picture | The user, on their profile (the Picture section).  System administrators can set or remove anyone's, to take down an unsuitable one. |
| Active Directory mode | Profiles can't be edited there, so the Picture section is on the user's details page instead. |
| Image rules | The same as group icons and repository logos (`Helpers/LogoImage.cs`): at most 1 MiB, decoded as an image (PNG, JPG, GIF, BMP, TIFF, ICO; never SVG), scaled down to fit 192×192 and stored as PNG. |
| Shape | Circles, so users don't look like groups (square icons). |
| No picture | Initials: the first letters of the first and last words of the name ("Jean-Luc Picard" is JP), on a colour fixed by the name, as for groups. |
| Commit authors | Matched to users by email address (any letter case).  An address shared by two users matches neither. |
| Gravatar | Only for commit authors who aren't users with a picture, and only when Settings allow it ("Use gravatar.com for other commit authors").  Installations from before 7.4.0 keep what they had: there, "Show commit author avatar" meant gravatar.com, so the new setting starts out the same as that one. |
| Who may see pictures | Anyone, signed in or not: commits of public repositories show them to anonymous visitors.  User ids are random, so pictures can't be listed. |

## Where pictures are shown

- The top bar: the menu on your name.
- Profiles (Edit and Details pages), with the Picture section.
- The Users list, group members, team members, and a repository's users and Owners.
- Commits, tags and blame, when "Show pictures of commit authors" is on in Settings.
- Pipelines and jobs: who started them.

## Implementation

- `Data/UserAvatarData.cs`: the `UserAvatar` table (user id, PNG, version), keyed by user id so Active Directory users work too, and so loading users never loads pictures.  `EFUserAvatarRepository` keeps the versions of all pictures in memory (every page asks who has one) and reads a picture only when a browser asks for it.  Update scripts `AddUserAvatars` for SQLite and SQL Server.  Deleting a user deletes their picture.
- `Account/Avatar/{id}?v={version}` serves the PNG.  The version changes with every new picture, so a request with the current version is cached by the browser for a year; other requests aren't cached.  `X-Content-Type-Options: nosniff`.
- `Account/UploadAvatar/{id}` and `Account/RemoveAvatar/{id}` (POST, form token): the user or a system administrator.
- `Helpers/AvatarHtml.cs`: `Html.UserAvatar(id, name, size)` and `Html.AuthorAvatar(name, email, gravatarUrl, size)`; sizes tiny (20px), small (32px), medium (64px), large (128px) and commit (65px).  Users are matched to commit emails once per request.
- Settings: `UseGravatar` in config.xml (`UsesGravatar` is `UseGravatar`, or `IsCommitAuthorAvatarVisible` while unset).

## Tests

- Unit (both databases): storing, replacing and removing pictures, versions, deleting a user, the update script, initials.
- Edge: uploading and removing (top bar, scaling to 192 pixels, anonymous access, 404 for users without a picture), refusing a file that isn't a picture, only the user and system administrators changing a picture, pictures in the Users list and next to commit authors (matched by email in another letter case, initials or gravatar.com for others, none when switched off).
