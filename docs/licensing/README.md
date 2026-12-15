# Qyokala Community License 1.0

The rights holder adopted this license on **December 13, 2026**, after approving
its wording. The complete authoritative text is in [LICENSE](../../LICENSE).
Its identifier is `LicenseRef-Qyokala-Community-1.0`.

This is a custom source-available license. Source can be studied and developed
under its terms; its commercial restrictions mean it is not open source under
the [Open Source Definition](https://opensource.org/osd). It is not AGPL, GPL,
or an unmodified PolyForm license.

## Community use

| Activity | Terms |
| --- | --- |
| Private local use and modification | Permitted for noncommercial use. Changes used only privately and locally do not have to be published. |
| Sharing a free fork | Permitted; recipients must receive complete source, changes, and build requirements under the same license. |
| Operating a free server for others | Permitted; every user must be offered complete source for the version actually running. |
| Voluntary donations without benefits | Permitted, including recurring donations that remain voluntary. |
| Donations purchasing VIP status, items, features, or priority | Prohibited; these are not Voluntary Donations under the license. |
| Selling builds, installers, access, accounts, subscriptions, or project-based hosting | Not authorized by the community license. |
| Monetization through advertising, paid sponsorships, or affiliate arrangements | Not authorized by the community license. |

Donation amounts have no stated ceiling. The license does not automatically cap
them at hosting costs. Access, features, and service priority must not depend on
donations, and disguised payments do not become permitted merely by being called
donations. A simple acknowledgement without purchased advertising or benefits
is permitted. See sections 3–4 of LICENSE for the complete terms.

## Complete source

Distributions must provide complete source to recipients at the same time.
Network services must offer source for the version actually running, rather
than merely linking to an upstream version different from the deployed server.

Source includes changes, build scripts, dependency-version information, and
required configuration templates. Credentials, private keys, player information,
logs, private databases, and third-party assets that cannot be redistributed
do not have to be disclosed. These exclusions do not permit withholding covered
code or non-secret build instructions.

Copyright/license notices must remain, changes must be identified, and forks
must not claim to be official projects or endorsed by the Original Developer
without authorization.

## Original Developer's commercial exception

The Original Developer is **qyokala-dev (Qyokala)** in the
[original repository](https://github.com/qyokala-dev/QyokalaPs-silver). Becoming a
fork author, contributor, maintainer, or server operator does not confer that
status or commercial exception.

The Original Developer may still sell or monetize material they own or have
separate, sufficient commercial permission to use. These terms do not transfer
third-party copyrights or automatically provide commercial rights over outside
contributions, fork additions, dependencies, the game client, or game material.
Additional contributor permissions must be explicitly agreed; the license does
not introduce an automatic copyright assignment or contributor agreement.

## Scope and related documents

Original backend and client-connection adapter code, scripts, tests, and
documentation are covered only to the extent owned or authorized by a Licensor.
`server/protocol/` and `server/content/` are excluded by default unless an
original file is separately and expressly identified as covered. These
exclusions neither create new permission nor add restrictions to rights
available under another license or applicable law.

Client-derived metadata in `client_bridge/include/bridge/BuildProfile.h`,
`client_bridge/build-profile-provenance.json`, and `client_bridge/manifests/`
has the same exclusion. Dependencies under `client_bridge/third_party/`
retain their original licenses.

Dependencies and third-party material retain their respective terms; see
[THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). This document is an
explanatory guide. If this summary differs from the authoritative text,
use the complete terms in [LICENSE](../../LICENSE).
