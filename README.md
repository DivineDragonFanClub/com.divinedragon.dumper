# Changelog

## 3.0.1

- Fix materials losing their textures when the project already has them as PNG (extracted before 3.0.0) and the new export brings them as TGA.

## 3.0.0

Breaking: these public members were removed; nothing in the Divine Dragon packages used them.

- `Dumper.ExtractAsset(string)` and `Dumper.ExtractAssets(string[])`: use `AssetRipperRequestBuilder` (`Export`, or `ExportInBackground`) or `Dumper.ExtractAssetsInBackground`.
- `ShaderUtils.GetExistingShaderNames`.
- `ScriptUtils.ExtractTypeInfo`, `ScriptUtils.IsStubScript`, `ScriptUtils.GetGuidFromMetaFile` and `ScriptUtils.TypeInfo`.
- `MetaFileParser.TryUpdateGuid`.
- `FileIdParser`.
- `SyncOperations` count properties (`NewFileCount`, `SkippedFileCount`, `DuplicateShaderCount`, `DuplicateAssemblyCount`, `GuidRemapCount`, `ScriptRemapCount`, `FileIdRemapCount`, `OrphanReferenceCount`): count the lists instead.
- `ScriptRemapOperation.TargetAssetPath`: use `AssetPath`.
- `UnityPathUtils.ToAbsolute` and `YamlStringNormalizer.NormalizeFile`.


## 1.1.2

- Add a hash map to use for replacing `path_` bone names that AssetRipper creates.
- Usually this repair triggers automatically on import of any `.anim` files, but a menu option allows it to be run manually on any previously imported animations. 

## 1.1.1

- Automated the lip and mouth mask fixing documented by BadAtGames26 at https://github.com/DivineDragonFanClub/Lythos/wiki/Fixing-Lip-Sync-Animations-for-uHeads. The  AssetPostprocessor script will automatically run when a uHead is imported.
- Added menu items for manually fixing heads that may be useful for people who imported heads before this tool, or have heads they created that they want to set up the masking for.