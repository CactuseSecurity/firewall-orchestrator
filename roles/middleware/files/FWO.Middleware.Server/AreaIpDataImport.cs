using FWO.Basics;
using FWO.Logging;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Config.Api;
using System.Text.Json;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Class handling the Area IP Data Import
    /// </summary>
    public class AreaIpDataImport(ApiConnection apiConnection, GlobalConfig globalConfig) : DataImportBase(apiConnection, globalConfig)
    {
        private List<ModellingNetworkArea> existingAreas = [];
        private const string LogMessageTitle = "Import Area IP Data";
        private const string LevelFile = "Import File";
        private const string LevelArea = "Area";

        /// <summary>
        /// Run the Area IP Data Import
        /// </summary>
        /// <param name="cancellationToken">Stops before the next file or area; nothing is saved or deleted when stopped while reading files.</param>
        public async Task<List<string>> Run(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<string> importfilePathAndNames = JsonSerializer.Deserialize<List<string>>(globalConfig.ImportSubnetDataPath) ?? throw new JsonException("Config Data could not be deserialized.");
            List<ModellingImportNwData> AllNwData = [];
            List<string> FailedImports = [];

            // iterate over all files
            foreach (var importfilePathAndName in importfilePathAndNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ImportSingleFile(importfilePathAndName, AllNwData, FailedImports);
            }

            // areas missing from the merged data get deleted, so only continue with the data of all files
            cancellationToken.ThrowIfCancellationRequested();
            // merge all data into a single list of areas
            ModellingImportNwData mergedNwData = MergeNetworkData(AllNwData);

            if (mergedNwData.Areas.Count > 0)
            {
                // the areas of a source that could not be read are missing from the merged data, so nothing may be
                // deleted then: the areas are not tagged with their source, and deleting removes them from all apps
                await SaveMergedNwData(mergedNwData, FailedImports.Count == 0, cancellationToken);
            }
            else
            {
                string messageText = $"No valid network data found in any of the following import files {string.Join(", ", importfilePathAndNames)}. No changes were made.";
                Log.WriteInfo(LogMessageTitle, messageText);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 2, LevelFile, messageText);
            }
            return FailedImports;
        }

        private async Task ImportSingleFile(string importfilePathAndName, List<ModellingImportNwData> allNwData, List<string> failedImports)
        {
            string importSourcePath = ImportPathPolicy.RemoveAllowedExtension(importfilePathAndName);
            List<string> validatedImportFiles = ValidateConfiguredImportSource(importSourcePath);
            string scriptPath = importSourcePath + ".py";
            if (validatedImportFiles.Contains(scriptPath) && !RunImportScript(scriptPath, null))
            {
                Log.WriteInfo(LogMessageTitle, $"Script {scriptPath} failed but trying to import from existing file.");
            }

            try
            {
                Log.WriteInfo(LogMessageTitle, $"Importing Area Network Data from file {importSourcePath}.json");
                ReadFile(importSourcePath + ".json");
                ModellingImportNwData nwData = JsonSerializer.Deserialize<ModellingImportNwData>(importFile) ?? throw new JsonException("File could not be parsed.");
                if (nwData.Areas.Count > 0)
                {
                    allNwData.Add(ConvertNwDataToRanges(nwData));
                }
                else
                {
                    Log.WriteInfo(LogMessageTitle, $"Nothing found to import in file {importSourcePath}.json");
                }
            }
            catch (Exception ex)
            {
                string errorText = $"Import from file {importSourcePath}.json could not be processed.";
                Log.WriteError(LogMessageTitle, errorText, ex);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 2, LevelFile, errorText);
                failedImports.Add(importSourcePath);
            }
        }

        private async Task SaveMergedNwData(ModellingImportNwData mergedNwData, bool deleteMissingAreas, CancellationToken cancellationToken)
        {
            int successCounter = 0;
            int failCounter = 0;
            int deleteCounter = 0;
            int deleteFailCounter = 0;

            existingAreas = await apiConnection.SendQueryAsync<List<ModellingNetworkArea>>(ModellingQueries.getAreas);

            foreach (ModellingImportAreaData incomingArea in mergedNwData.Areas)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await SaveArea(incomingArea))
                {
                    ++successCounter;
                }
                else
                {
                    ++failCounter;
                }
            }
            List<ModellingNetworkArea> areasToDelete = [];
            if (deleteMissingAreas)
            {
                areasToDelete = [.. existingAreas.Where(existingArea => mergedNwData.Areas.All(area => area.IdString != existingArea.IdString))];
            }
            else
            {
                string skipText = "Some import files could not be processed, so no areas missing from the imported data are deleted.";
                Log.WriteWarning(LogMessageTitle, skipText);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 1, LevelFile, skipText);
            }
            foreach (ModellingNetworkArea areaToDelete in areasToDelete)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await DeleteArea(areaToDelete))
                {
                    ++deleteCounter;
                }
                else
                {
                    ++deleteFailCounter;
                }
            }

            string messageText = $"Imported {successCounter} areas successfully, {failCounter} areas failed. Deleted {deleteCounter} areas, {deleteFailCounter} failed.";
            Log.WriteInfo(LogMessageTitle, messageText);
            await AddLogEntry(GlobalConst.kImportAreaSubnetData, 0, LevelFile, messageText);
        }

        private static ModellingImportNwData ConvertNwDataToRanges(ModellingImportNwData nwData)
        {
            ModellingImportNwData result = new();

            foreach (ModellingImportAreaData area in nwData.Areas)
            {
                result.Areas.Add(ConvertAreaToRanges(area));
            }

            return result;
        }

        private static ModellingImportAreaData ConvertAreaToRanges(ModellingImportAreaData area)
        {
            ModellingImportAreaData newArea = new(area.Name, area.IdString);
            foreach (ModellingImportAreaIpData ipData in area.IpData)
            {
                newArea.IpData.Add(ConvertIpDataToRange(ipData));
            }
            return newArea;
        }

        // convert arbitrary IP data contained in .Ip (1.2.3.4/32 | 1.2.3.0/24) to a range
        private static ModellingImportAreaIpData ConvertIpDataToRange(ModellingImportAreaIpData importAreaIpData)
        {
            ModellingImportAreaIpData ipData = new()
            {
                Name = importAreaIpData.Name,
            };
            (ipData.Ip, ipData.IpEnd) = IpOperations.SplitIpToRange(importAreaIpData.Ip);
            return ipData;
        }

        private static ModellingImportAreaData MergeArea(ModellingImportAreaData area1, ModellingImportAreaData area2)
        {
            List<ModellingImportAreaIpData> deepCopyIpData = area1.IpData.Select(item => item.Clone()).ToList();
            ModellingImportAreaData resultArea = new(area1.Name, area1.IdString, deepCopyIpData); // make a copy of area1 including all IP data in the list

            foreach (ModellingImportAreaIpData ipRange in area2.IpData)
            {
                bool found = false;
                foreach (var existingIpRange in area1.IpData)
                {
                    if (ipRange.Ip == existingIpRange.Ip && ipRange.IpEnd == existingIpRange.IpEnd)
                    {
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    resultArea.IpData.Add(ipRange);
                }
            }
            return resultArea;
        }

        private static ModellingImportNwData MergeNetworkData(List<ModellingImportNwData> AllNwData)
        {
            ModellingImportNwData mergedNwData = new();

            foreach (ModellingImportNwData nwData in AllNwData)
            {
                foreach (ModellingImportAreaData area in nwData.Areas)
                {
                    // find the current area in the merged data
                    ModellingImportAreaData? existingArea = mergedNwData.Areas.FirstOrDefault(_ => _.IdString == area.IdString);
                    if (existingArea is null)
                    {
                        mergedNwData.Areas.Add(area);
                    }
                    else
                    {
                        // replace the existing area with a merge of existing and newly found
                        mergedNwData.Areas.Remove(existingArea);
                        mergedNwData.Areas.Add(MergeArea(existingArea, area));
                    }
                }
            }
            return mergedNwData;
        }

        private async Task<bool> SaveArea(ModellingImportAreaData incomingArea)
        {
            try
            {
                ModellingNetworkArea? existingArea = existingAreas.FirstOrDefault(x => x.IdString == incomingArea.IdString);
                if (existingArea == null)
                {
                    await NewArea(incomingArea);
                }
                else
                {
                    await UpdateArea(incomingArea, existingArea);
                }
            }
            catch (Exception exc)
            {
                string errorText = $"Area {incomingArea.Name}({incomingArea.IdString}) could not be processed.";
                Log.WriteError(LogMessageTitle, errorText, exc);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 1, LevelArea, errorText);
                return false;
            }
            return true;
        }

        private async Task NewArea(ModellingImportAreaData incomingArea)
        {
            var AreaVar = new
            {
                name = incomingArea.Name,
                idString = incomingArea.IdString,
                creator = GlobalConst.kImportAreaSubnetData
            };
            ReturnId[]? areaIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.newArea, AreaVar)).ReturnIds;
            if (areaIds != null)
            {
                foreach (var ipData in incomingArea.IpData)
                {
                    var ipDataVar = new
                    {
                        name = ipData.Name,
                        ip = ipData.Ip,
                        ipEnd = ipData.IpEnd,
                        importSource = GlobalConst.kImportAreaSubnetData
                    };

                    ReturnId[]? ipDataIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.newAreaIpData, ipDataVar)).ReturnIds;
                    if (ipDataIds != null)
                    {
                        var Vars = new
                        {
                            nwObjectId = ipDataIds[0].NewIdLong,
                            nwGroupId = areaIds[0].NewIdLong
                        };
                        await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.addNwObjectToNwGroup, Vars);
                    }
                }
            }
        }

        private async Task UpdateArea(ModellingImportAreaData incomingArea, ModellingNetworkArea existingArea)
        {
            if (existingArea.IsDeleted)
            {
                await ReactivateArea(existingArea);
            }
            List<ModellingImportAreaIpData> ipDataToAdd = [.. incomingArea.IpData];
            List<NetworkDataWrapper> ipDataToDelete = [.. existingArea.IpData];
            foreach (var existingSubnet in existingArea.IpData)
            {
                foreach (var incomingSubnet in incomingArea.IpData)
                {
                    if (incomingSubnet.Name == existingSubnet.Content.Name && incomingSubnet.Ip == existingSubnet.Content.Ip?.StripOffNetmask() &&
                        (incomingSubnet.IpEnd == existingSubnet.Content.IpEnd?.StripOffNetmask()))
                    {
                        existingSubnet.Content.Ip = existingSubnet.Content.Ip.StripOffNetmask();
                        existingSubnet.Content.IpEnd = existingSubnet.Content.IpEnd?.StripOffNetmask();
                        ipDataToAdd.Remove(incomingSubnet);
                        ipDataToDelete.Remove(existingSubnet);
                    }
                }
            }
            foreach (var ipData in ipDataToDelete)
            {
                await apiConnection.SendQueryAsync<ReturnIdWrapper>(OwnerQueries.deleteAreaIpData, new { id = ipData.Content.Id });
            }
            foreach (var subnet in ipDataToAdd)
            {
                var SubnetVar = new
                {
                    name = subnet.Name,
                    ip = subnet.Ip,
                    ipEnd = subnet.IpEnd,
                    importSource = GlobalConst.kImportAreaSubnetData
                };
                ReturnId[]? ipData = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.newAreaIpData, SubnetVar)).ReturnIds;
                if (ipData != null)
                {
                    var Vars = new
                    {
                        nwObjectId = ipData[0].NewIdLong,
                        nwGroupId = existingArea.Id,
                    };
                    await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.addNwObjectToNwGroup, Vars);
                }
            }
        }

        private async Task<bool> DeleteArea(ModellingNetworkArea area)
        {
            try
            {
                await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.setNwGroupDeletedState, new { id = area.Id, deleted = true });
                await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.removeSelectedNwGroupObjectFromAllApps, new { nwGroupId = area.Id });
            }
            catch (Exception exc)
            {
                string errorText = $"Outdated Area {area.Name} could not be deleted.";
                Log.WriteError(LogMessageTitle, errorText, exc);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 1, LevelArea, errorText);
                return false;
            }
            return true;
        }

        private async Task ReactivateArea(ModellingNetworkArea area)
        {
            try
            {
                await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.setNwGroupDeletedState, new { id = area.Id, deleted = false });
            }
            catch (Exception exc)
            {
                string errorText = $"Area {area.Name}({area.IdString}) could not be reactivated.";
                Log.WriteError(LogMessageTitle, errorText, exc);
                await AddLogEntry(GlobalConst.kImportAreaSubnetData, 1, LevelArea, errorText);
            }
        }
    }
}
