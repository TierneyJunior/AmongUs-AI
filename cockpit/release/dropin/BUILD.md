# Drop-in preview for EHR AI beta.4

Use Windows, the .NET SDK 8.0.428 and Python 3.13 x64. Follow the beta.4 source guide to prepare the matching game references. Use the two original [beta.4 archives](https://github.com/TierneyJunior/AmongUs-AI/releases/tag/v0.4.0-beta.4). Extract the source in an empty directory, then overlay the release and successor folders from this supplement. Keep the original play ZIP intact. Run from the extracted source directory with the play ZIP in its parent folder.

~~~powershell
$ref = Read-Host 'Path to the prepared PC 7784 and EHR 8.1.2 reference folder'
& .\successor\tools\private_host_helper\Build-PrivateHost.ps1 -ReferenceRoot $ref -OutputDirectory .\direct -DropIn
py -3.13 -ISB .\release\dropin\pack.py ..\EHR-AI-0.4.0-beta.4-private.zip .\direct\EHRAI.PrivateHost.dll .\EHR-AI-drop-in.zip
~~~

The new plugin goes in BepInEx/plugins. Only this DLL is loaded by BepInEx. It embeds a copy of attach.py for comparison with the external script. Preserve its exact bytes. The nested Runtime directory retains the unchanged beta.4 package for the controller integrity check. Its recorded helper hash identifies the original launcher binary, not the active drop-in plugin. Use the drop-in build.json for the actual plugin hash. The original source manifest covers the unmodified beta.4 archive only.

See Read me.txt for use and removal. The direct installation uses the selected game and normal Windows profile in place. The controller observes the host process through a query and wait handle and has no authority to terminate it.
