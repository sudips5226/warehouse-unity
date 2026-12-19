# Notes for working on this repo
- Unity 6.3 LTS (6000.3.31f1), URP. No Unity Editor is used by hand: `TrialBuild.BuildIOS` generates the scene,
  soldier prefab, animator controller and materials into `Assets/Generated` and builds iOS. CI is the only runner.
- Never commit Mixamo .fbx files here (only their .meta files): CI copies them from private game1-anims.
- Legacy Input Manager (activeInputHandler 0) and uGUI built from code (`Hud.cs`); no Input System package.
- `TrialShots.Take` renders pictures on the CI machine (software Vulkan under xvfb, enableGpu: true).
