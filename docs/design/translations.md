# Translations

Bonobo's pages are in English and 15 other languages: Czech (cs-CZ), Danish (da-DK), German (de-DE), Spanish (es-ES), French (fr-FR), Italian (it-IT), Japanese (ja-JP), Polish (pl-PL), Brazilian Portuguese (pt-BR), Russian (ru-RU), Swedish (sv-SE), Turkish (tr-TR), Simplified Chinese (zh-CN) and Traditional Chinese (zh-TW, zh-HK).

## How a language is chosen

1. The language a visitor picks with the language switch (`Home/ChangeCulture`), kept for the session.
2. Otherwise the language set in Settings.
3. Otherwise the browser's preferred languages, matched by `Configuration/SupportedLanguages.cs`: an exact match (`de-DE`), then the language alone (`de`, `de-AT` → German; `pt-PT` → Brazilian Portuguese; Chinese with Taiwan, Hong Kong, Macau or the Traditional script → Traditional, other Chinese → Simplified).
4. Otherwise English.

A string a language lacks falls back to English, but the tests make sure none lacks any.

## Rules for new or changed text

- Every string is in `App_GlobalResources/Resources.resx` (English, with `Resources.Designer.cs`) and in each `Resources.<language>.resx`.  `TranslationTest` fails when a language lacks a string, has one English no longer has, or changes a `{0}` placeholder or an HTML tag.
- When the English of a string changes in meaning, translate it again in every language (the test can't see that).
- A new language needs its file in the project (`EmbeddedResource`) and its name in `SupportedLanguages`; the test checks that the three agree.
- Words that are code, commands, file names or CI keywords (`read_repository`, `.gitlab-ci.yml`, `include: local`, `git remote set-url`) stay as they are.
- Each language keeps the form of address it already used, and the terms below.

## Terms

Most follow GitLab's own translations, so that people who use both see the same words.

| Language | Repository | Group / subgroup | Owner, Maintainer, Developer, Reporter | Access token | Scope | Pipeline, runner, job, artifacts | Address |
|---|---|---|---|---|---|---|---|
| cs-CZ | repozitář | skupina / podskupina | Vlastník, Správce, Vývojář, Reportér | přístupový token | rozsah | pipeline, runner, úloha, artefakty | vy |
| da-DK | arkiv | gruppe / undergruppe (teams are "team") | Ejer, Vedligeholder, Udvikler, Reporter | adgangstoken | omfang | pipeline, runner, job, artefakter | du |
| de-DE | Repository | Gruppe / Untergruppe | Eigentümer, Maintainer, Entwickler, Reporter | Zugriffstoken | Bereich | Pipeline, Runner, Job, Artefakte | Sie |
| es-ES | repositorio | grupo / subgrupo | Propietario, Mantenedor, Desarrollador, Informador | token de acceso | ámbito | pipeline, runner, trabajo, artefactos | usted |
| fr-FR | dépôt | groupe / sous-groupe | Propriétaire, Mainteneur, Développeur, Rapporteur | jeton d'accès | portée | pipeline, runner, job, artefacts | vous |
| it-IT | repository | gruppo / sottogruppo | Proprietario, Maintainer, Sviluppatore, Reporter | token di accesso | ambito | pipeline, runner, job, artefatti | tu |
| ja-JP | リポジトリ | グループ / サブグループ | オーナー, メンテナー, デベロッパー, レポーター | アクセストークン | スコープ | パイプライン, Runner, ジョブ, アーティファクト | です/ます |
| pl-PL | repozytorium | grupa / podgrupa | Właściciel, Opiekun, Programista, Reporter | token dostępu | zakres | potok, runner, zadanie, artefakty | ty |
| pt-BR | repositório | grupo / subgrupo | Proprietário, Mantenedor, Desenvolvedor, Relator | token de acesso | escopo | pipeline, runner, job, artefatos | você |
| ru-RU | репозиторий | группа / подгруппа | Владелец, Сопровождающий, Разработчик, Репортёр | токен доступа | область | конвейер, раннер, задание, артефакты | Вы |
| sv-SE | repositorium | grupp / undergrupp (teams are "team") | Ägare, Underhållare, Utvecklare, Rapportör | åtkomsttoken | omfång | pipeline, runner, jobb, artefakter | du |
| tr-TR | depo | grup / alt grup | Sahip, Bakımcı, Geliştirici, Raporlayıcı | erişim belirteci | kapsam | pipeline, runner, iş, yapıtlar | siz |
| zh-CN | 仓库 | 群组 / 子群组 | 所有者, 维护者, 开发者, 报告者 | 访问令牌 | 范围 | 流水线, Runner, 作业, 产物 | 您 |
| zh-TW, zh-HK | 儲存庫 | 群組 / 子群組 | 擁有者, 維護者, 開發者, 報告者 | 存取權杖 | 範圍 | 管線, Runner, 作業, 產物 | 您 |

A repository's administrators are its Owners (the same word as the group role), and the site-wide role is "System administrator" in every language.

## History

- Upstream (6.5) had about 270 strings translated per language; everything added since (groups, CI/CD, appearance, access tokens, pictures) was English only until 7.4.0, when every language was completed with AI assistance.  Corrections from native speakers are welcome.
- Italian was in the code but never in the project, so it was never built; it ships from 7.4.0.
- Afrikaans (af-ZA) was a pseudo-translation (accented English for spotting untranslated text), never real Afrikaans; it was removed in 7.4.0.
- Danish and Swedish called teams "grupper"; with groups a feature of their own, teams became "team(s)".
- Simplified Chinese used 库 for repository; it now uses 仓库, as GitLab does.
