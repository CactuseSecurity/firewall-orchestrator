namespace FWO.Data.Modelling
{
    public class ModellingManagedIdString
    {
        private string IdString = "";
        private const string separator = "-";

        public ModellingNamingConvention NamingConvention { get; set; } = new();


        public ModellingManagedIdString()
        { }

        public ModellingManagedIdString(string idstring)
        {
            IdString = idstring;
            NamingConvention = new();
        }

        public ModellingManagedIdString(ModellingManagedIdString managedIdstring)
        {
            IdString = managedIdstring.IdString;
            NamingConvention = managedIdstring.NamingConvention;
        }

        public string Whole
        {
            get
            {
                return IdString;
            }
            set
            {
                IdString = value;
            }
        }

        public string FixedPart
        {
            get
            {
                return IdString.Length >= NamingConvention.FixedPartLength ? IdString.Substring(0, NamingConvention.FixedPartLength) : IdString;
            }
            set
            {
                string valueToInsert = value.Length > NamingConvention.FixedPartLength ? value.Substring(0, NamingConvention.FixedPartLength) : value;
                valueToInsert = FillFixedIfNecessary(valueToInsert, "?");
                if (IdString.Length >= NamingConvention.FixedPartLength)
                {
                    IdString = string.Concat(valueToInsert, IdString.AsSpan(NamingConvention.FixedPartLength));
                }
                else
                {
                    IdString = valueToInsert;
                }
            }
        }

        public string AppPart
        {
            get
            {
                if (!NamingConvention.UseAppPart || !AppPartExisting())
                {
                    return "";
                }
                return IdString.Substring(NamingConvention.FixedPartLength, AppPartEnd() - NamingConvention.FixedPartLength + 1);
            }
            set
            {
                if (NamingConvention.UseAppPart)
                {
                    IdString = FillFixedIfNecessary(IdString);
                    IdString = string.Concat(IdString.AsSpan(0, NamingConvention.FixedPartLength), value, FreePart);
                }
            }
        }

        public string CombinedFixPart
        {
            get
            {
                return FixedPart + (AppPart.EndsWith(separator) ? AppPart.Substring(0, AppPart.Length - 1) : AppPart);
            }
            set
            {
                IdString = value + FreePart;
            }
        }

        public string Separator
        {
            get
            {
                return NamingConvention.UseAppPart && AppPart.EndsWith(separator) ? separator : "";
            }
            set
            {
                if (NamingConvention.UseAppPart)
                {
                    AppPart += value;
                }
            }
        }

        public string FreePart
        {
            get
            {
                if (NamingConvention.UseAppPart && AppPartExisting())
                {
                    int appPartEnd = AppPartEnd();
                    int startIndex = appPartEnd + 1;
                    if (startIndex >= 0 && startIndex < IdString.Length)
                    {
                        return IdString.Substring(startIndex);
                    }
                    else
                    {
                        return string.Empty;
                    }
                }
                else
                {
                    int startIndex = NamingConvention.FixedPartLength;
                    if (startIndex >= 0 && startIndex < IdString.Length)
                    {
                        return IdString.Substring(startIndex);
                    }
                    else
                    {
                        return string.Empty;
                    }
                }
            }
            set
            {
                IdString = FillFixedIfNecessary(IdString);
                int insertIndex = AppPartExisting() ? AppPartEnd() + 1 : NamingConvention.FixedPartLength;
                if (insertIndex >= 0 && insertIndex <= IdString.Length)
                {
                    IdString = string.Concat(IdString.AsSpan(0, insertIndex), value);
                }
                else
                {
                    IdString += value;
                }
            }
        }

        public void SetAppPartFromExtId(string extAppId)
        {
            string zoneType = GetZoneType(extAppId);
            int idx = extAppId.IndexOf(separator);
            string appNumber = idx > 0 ? extAppId.Substring(idx + 1) : "";
            AppPart = zoneType + appNumber + separator;
        }

        /// <summary>
        /// Derives the zone type digit from the prefix of an external app id: "0" for APP, "1" for COM, "?" otherwise.
        /// </summary>
        private static string GetZoneType(string extAppId)
        {
            if (extAppId.StartsWith("APP"))
            {
                return "0";
            }
            if (extAppId.StartsWith("COM"))
            {
                return "1";
            }
            return "?";
        }

        public void SetAppPartFromExtIdAZ(string extAppId)
        {
            string zoneType = GetZoneType(extAppId);
            int idx = extAppId.IndexOf('-');
            string appNumber = idx > 0 ? extAppId.Substring(idx + 1) : "";
            AppPart = zoneType + appNumber;
            IdString = $"{NamingConvention.AppZone}{zoneType}{appNumber}";
        }

        public void ConvertAreaToAppRoleFixedPart(string areaIdString)
        {
            FixedPart = ConvertAreaToAppRole(areaIdString, NamingConvention);
        }

        /// <summary>
        /// Converts the fixed part of an area identifier into the fixed part of an app role identifier.
        /// </summary>
        /// <param name="areaIdString">identifier of the network area</param>
        /// <param name="namingConvention">naming convention to apply, patterns may be null in stored configs</param>
        /// <returns>the app role fixed part or the unchanged area identifier if it is too short</returns>
        public static string ConvertAreaToAppRole(string areaIdString, ModellingNamingConvention namingConvention)
        {
            if (areaIdString.Length >= namingConvention.FixedPartLength)
            {
                int convLength = Math.Min(namingConvention.NetworkAreaPattern?.Length ?? 0, namingConvention.FixedPartLength);
                return areaIdString.Substring(0, namingConvention.FixedPartLength).Remove(0, convLength).Insert(0, namingConvention.AppRolePattern ?? "");
            }
            return areaIdString;
        }

        /// <summary>
        /// Converts the fixed part of an app role identifier back into the fixed part of an area identifier.
        /// </summary>
        /// <param name="appRoleIdString">identifier of the app role</param>
        /// <param name="namingConvention">naming convention to apply, patterns may be null in stored configs</param>
        /// <returns>the area fixed part or an empty string if the app role identifier is too short</returns>
        public static string ConvertAppRoleToArea(string appRoleIdString, ModellingNamingConvention namingConvention)
        {
            int convLength = Math.Min(namingConvention.AppRolePattern?.Length ?? 0, namingConvention.FixedPartLength);
            if (appRoleIdString.Length >= namingConvention.FixedPartLength)
            {
                return appRoleIdString.Substring(0, namingConvention.FixedPartLength).Remove(0, convLength).Insert(0, namingConvention.NetworkAreaPattern ?? "");
            }
            return "";
        }


        private int AppPartEnd()
        {
            return IdString.IndexOf(separator);
        }

        private bool AppPartExisting()
        {
            return AppPartEnd() > NamingConvention.FixedPartLength && IdString.Length >= AppPartEnd();
        }

        private string FillFixedIfNecessary(string idString, string filler = " ")
        {
            if (idString.Length < NamingConvention.FixedPartLength)
            {
                int positionsToFill = NamingConvention.FixedPartLength - idString.Length;
                for (int i = 0; i < positionsToFill; i++)
                {
                    idString += filler;
                }
            }
            return idString;
        }
    }
}
