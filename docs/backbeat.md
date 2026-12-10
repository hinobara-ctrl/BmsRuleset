# Backbeat integration

1. Install songs in Backbeat.
2. In osu!lazer, open **BMS** settings and find **Backbeat integration** under **Beatmap management**.
3. Select the folder containing `backbeat.db`. On Windows the default is `%LOCALAPPDATA%\backbeat`.
4. Enable the integration. Stay at the main menu or song select while the first import runs. Use **Synchronise now** to check immediately.

BMS, BME, BML and PMS charts appear in song select after Backbeat finishes downloading their resources. Returning from gameplay resumes pending synchronisation.

Sync is additive. Imported maps stay in lazer when you disable integration, switch stores, or remove songs from Backbeat. A map deleted in lazer can return the next time the store is reconciled, including when lazer restarts or you synchronise manually.

Keep the ruleset's `bms-backbeat-v2` folder in the lazer data directory so imported maps retain their audio, backgrounds and previews. BMS stores independent resource copies, shared by charts in the same asset group, up to a cumulative 512 MiB limit for resources. Charts in groups beyond that limit stay pending.

When multiple Backbeat variants contain the same chart bytes, lazer imports one playable variant. A difficulty that arrives later can appear in a separate set while sharing the same resources. Bundles with parent-directory references, incompatible names or colliding resource paths are skipped. Review the sync status and BMS logs to identify skipped bundles. If a temporary problem persists, use **Synchronise now** after resolving it.
