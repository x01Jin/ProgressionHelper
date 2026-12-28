## Summary

- What changed and why.

## Verification

- [ ] Compiled with 0 errors and 0 warnings
- [ ] Passed `dotnet test tests/ProgressionHelper.Tests/ProgressionHelper.Tests.csproj` in Debug and Release
- [ ] Tested live in-game via **Build + Reload** with zero `client.log` errors
- [ ] Verified affected items with **No Spoilers** on and off

## Checklist

- [ ] No hardcoded mod-specific item, NPC, or boss lists
- [ ] New static state or textures are cleaned up in `Unload()`
- [ ] Updated `ARCHITECTURE.md` or `README.md` if behavior or layout changed
