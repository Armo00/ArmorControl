# Retro Landing source history

ArmorControl is the maintenance home for Retro Landing. Edit the controller and KSP adapters in this directory and build ArmorControl normally. The flight and map toolbar opens the original in-game window. That window and the web page share control, status and settings.

The `Upstream` folder records where the code entered ArmorControl. `upstream-revision.txt` identifies the imported `KSP_Landing_Assist` commit, and `armorcontrol.patch` records the integration changes at migration. Builds and future edits use the sources here.

See the [maintenance notes](../../../docs/landing/MAINTENANCE.zh-CN.md) and [Agent Board](../../../BOARD.md) for flight findings and regression checks. Install the integrated ArmorControl DLL and web files together. If the old standalone DLL was installed, remove it before starting KSP. The integrated controller imports the previous landing settings on first use and saves them in `GameData/ArmorControl/PluginData/RetroLanding.cfg`.
