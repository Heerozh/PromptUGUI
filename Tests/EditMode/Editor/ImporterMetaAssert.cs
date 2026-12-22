using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace PromptUGUI.Tests.Editor
{
    internal static class ImporterMetaAssert
    {
        /// <summary>
        /// The .meta body belongs to the overriding importer, not to the native one that imported the file
        /// first — otherwise Unity 7 warns "ScriptedImporter object at version 1" on every single import.
        /// </summary>
        public static void IsWrittenForAScriptedImporter(string path)
        {
            StringAssert.Contains("\nScriptedImporter:", File.ReadAllText(path + ".meta"));

            var warnings = new List<string>();
            void Collect(string message, string stack, LogType type)
            {
                if (message.Contains("below the supported minimum")) warnings.Add(message);
            }

            UnityEngine.Application.logMessageReceived += Collect;
            try
            {
                AssetDatabase.ImportAsset(path,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }
            finally
            {
                UnityEngine.Application.logMessageReceived -= Collect;
            }
            CollectionAssert.IsEmpty(warnings);
        }
    }
}
