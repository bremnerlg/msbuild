// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#if !NETFRAMEWORK

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

// lc.exe loads the licensed components' assemblies by name, which trimming analysis can't follow.
#pragma warning disable IL2026, IL2057, IL2072

namespace Microsoft.Build.Tasks
{
    /// <summary>
    /// dnvlf: the license compiler (lc.exe) for MSBuild on .NET.
    /// Reads .licx files, asks each listed component's license provider for its design-time license key,
    /// and writes the keys to a .licenses file in the format lc.exe writes: a BinaryFormatter stream of
    /// <c>object[] { LICENSETARGET, Hashtable { AssemblyQualifiedName -> key } }</c>, which the
    /// .NET Framework <c>LicenseManager</c> reads at run time.
    /// </summary>
    internal static class LicenseCompiler
    {
        /// <summary>Load factor of a default .NET Framework Hashtable, as serialized.</summary>
        private const float HashtableLoadFactor = 0.72f;

        /// <summary>Bucket counts a .NET Framework Hashtable grows through (HashHelpers.primes).</summary>
        private static readonly int[] HashtablePrimes =
        [
            3, 7, 11, 17, 23, 29, 37, 47, 59, 71, 89, 107, 131, 163, 197, 239, 293, 353, 431, 521, 631, 761, 919,
            1103, 1327, 1597, 1931, 2333, 2801, 3371, 4049, 4861, 5839, 7013, 8419, 10103, 12143, 14591,
            17519, 21023, 25229, 30293, 36353, 43627, 52361, 62851, 75431, 90523, 108631, 130363, 156437,
            187751, 225307, 270371, 324449, 389357, 467237, 560689, 672827, 807403, 968897, 1162687, 1395263,
            1674319, 2009191, 2411033, 2893249, 3471899, 4166287, 4999559, 5999471, 7199369,
        ];

        /// <summary>Past the end of <see cref="HashtablePrimes"/>, HashHelpers.GetPrime skips primes p with (p - 1) divisible by this.</summary>
        private const int HashtableHashPrime = 101;

        /// <summary>File name of the core library, present in every folder of .NET Framework reference assemblies.</summary>
        private const string MscorlibFileName = "mscorlib.dll";

        /// <summary>Simple name of the .NET Framework core library, the core assembly of the metadata context.</summary>
        private const string CoreAssemblyName = "mscorlib";

        /// <summary>Name of the folder of .NET Framework facade reference assemblies.</summary>
        private const string FacadesFolderName = "Facades";

        /// <summary>Folder of the SDK's dnvlf files, next to this assembly.</summary>
        private const string DnvlfFolderName = "dnvlf";

        /// <summary>Subfolder of <see cref="DnvlfFolderName"/> with .NET builds of .NET Framework assemblies that .NET only ships as packages.</summary>
        private const string CompatibilityFolderName = "netcore";

        /// <summary>Name of the collectible load context the license providers run in.</summary>
        private const string LoadContextName = "dnvlf-LC";

        /// <summary>
        /// Compiles the .licx files into one .licenses file.
        /// </summary>
        /// <param name="log">Task logger.</param>
        /// <param name="sources">The .licx files.</param>
        /// <param name="licenseTarget">File name of the executable the licenses are for, e.g. <c>MyApp.exe</c>.</param>
        /// <param name="outputLicense">Path of the .licenses file to write.</param>
        /// <param name="referencedAssemblies">The project's resolved references, searched for the licensed components.</param>
        /// <returns>True when the .licenses file was written.</returns>
        internal static bool Compile(TaskLoggingHelper log, ITaskItem[] sources, string licenseTarget, string outputLicense, ITaskItem[]? referencedAssemblies)
        {
            // Every reference can be read as metadata. Only non-framework references can be executed:
            // framework reference assemblies have no code, and the running .NET supplies those types instead.
            List<string> metadataPaths = [];
            Dictionary<string, string> assemblyPaths = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, bool> frameworkFolders = new(StringComparer.Ordinal);
            foreach (ITaskItem reference in referencedAssemblies ?? [])
            {
                string path = Path.GetFullPath(reference.ItemSpec);
                if (!File.Exists(path))
                {
                    continue;
                }

                metadataPaths.Add(path);
                string folder = Path.GetDirectoryName(path) ?? string.Empty;
                if (!frameworkFolders.TryGetValue(folder, out bool isFrameworkReference))
                {
                    // The FrameworkFile metadata is not used: the facade references that come from outside the
                    // reference resolution do not carry it.
                    isFrameworkReference = File.Exists(Path.Combine(folder, MscorlibFileName))
                        || string.Equals(Path.GetFileName(folder), FacadesFolderName, StringComparison.OrdinalIgnoreCase);
                    frameworkFolders[folder] = isFrameworkReference;
                }

                if (!isFrameworkReference)
                {
                    assemblyPaths[Path.GetFileNameWithoutExtension(path)] = path;
                }
            }

            // .NET Framework assemblies that .NET only ships as packages (System.Security.Permissions,
            // System.Drawing.Common, ...) come from the SDK's dnvlf/netcore folder.
            string compatibilityFolder = Path.Combine(
                Path.GetDirectoryName(typeof(LicenseCompiler).Assembly.Location) ?? string.Empty, DnvlfFolderName, CompatibilityFolderName);
            AssemblyLoadContext loadContext = new(LoadContextName, isCollectible: true);
            loadContext.Resolving += (context, name) =>
            {
                if (name.Name is not null && assemblyPaths.TryGetValue(name.Name, out string? path))
                {
                    return context.LoadFromAssemblyPath(path);
                }

                return LoadFromCompatibilityFolder(context, compatibilityFolder, name);
            };

            // The licensed component itself is only read as metadata: loading it as code can need libraries
            // that only exist on Windows (System.Drawing, Windows Forms), while its license provider rarely does.
            // Code in the provider's dependencies can reference .NET Framework assemblies through the default load
            // context (type forwards), so that context gets the same fallback while the task runs.
            Func<AssemblyLoadContext, AssemblyName, Assembly?> defaultResolving = (context, name) =>
                LoadFromCompatibilityFolder(context, compatibilityFolder, name);
            AssemblyLoadContext.Default.Resolving += defaultResolving;

            SavedKeyLicenseContext licenseContext = new();
            try
            {
                // Created inside the try, so the resolving handler and the load context above are released
                // even when the references have no core library.
                using MetadataLoadContext metadataContext = new(new PathAssemblyResolver(metadataPaths), CoreAssemblyName);
                foreach (ITaskItem source in sources)
                {
                    foreach (string rawLine in File.ReadAllLines(source.ItemSpec))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith('#'))
                        {
                            continue;
                        }

                        int comma = line.IndexOf(',');
                        string typeName = (comma < 0 ? line : line.Substring(0, comma)).Trim();
                        string? assemblyName = comma < 0 ? null : line.Substring(comma + 1).Trim();
                        try
                        {
                            Type type = assemblyName is null
                                ? FindTypeInReferences(metadataContext, metadataPaths, typeName)
                                : metadataContext.LoadFromAssemblyName(new AssemblyName(assemblyName)).GetType(typeName, throwOnError: true)!;

                            // lc.exe creates the component, whose constructor asks its license provider for a license.
                            // Asking the provider directly gives the same saved key without running the component's
                            // constructor.
                            Type? providerType = FindLicenseProviderType(type, loadContext);
                            if (providerType is null)
                            {
                                log.LogMessage(MessageImportance.Low, "dnvlf: '{0}' has no license provider.", line);
                                continue;
                            }

                            LicenseProvider provider = (LicenseProvider)Activator.CreateInstance(providerType, nonPublic: true)!;
                            provider.GetLicense(licenseContext, type, null, allowExceptions: false)?.Dispose();
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            log.LogWarning("dnvlf: could not get a design-time license for '{0}' from '{1}': {2}", line, source.ItemSpec, ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is BadImageFormatException)
            {
                // A .licx file that can't be read, or references with no readable core library.
                log.LogErrorFromException(ex);
                return false;
            }
            finally
            {
                AssemblyLoadContext.Default.Resolving -= defaultResolving;
                loadContext.Unload();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputLicense))!);
            File.WriteAllBytes(outputLicense, SerializeLicenses(licenseTarget.ToUpperInvariant(), licenseContext.SavedKeys));
            return !log.HasLoggedErrors;
        }

        /// <summary>
        /// Loads an assembly from the SDK's dnvlf/netcore folder of .NET builds of .NET Framework assemblies.
        /// </summary>
        /// <param name="context">The load context to load into.</param>
        /// <param name="compatibilityFolder">Full path of the dnvlf/netcore folder.</param>
        /// <param name="name">The assembly being resolved.</param>
        /// <returns>The loaded assembly, or null when the folder has no file for that name.</returns>
        private static Assembly? LoadFromCompatibilityFolder(AssemblyLoadContext context, string compatibilityFolder, AssemblyName name)
        {
            string compatibilityPath = Path.Combine(compatibilityFolder, name.Name + ".dll");
            return File.Exists(compatibilityPath) ? context.LoadFromAssemblyPath(compatibilityPath) : null;
        }

        /// <summary>
        /// Finds a type named in a .licx line without an assembly name, the way lc.exe does: in the core library
        /// first, then in each of the project's references.
        /// </summary>
        /// <param name="metadataContext">Metadata context over the project's references.</param>
        /// <param name="metadataPaths">Full paths of the project's references, in reference order.</param>
        /// <param name="typeName">Full name of the type.</param>
        /// <returns>The type, as a metadata-only type.</returns>
        /// <exception cref="TypeLoadException">No reference defines the type.</exception>
        private static Type FindTypeInReferences(MetadataLoadContext metadataContext, List<string> metadataPaths, string typeName)
        {
            Type? type = metadataContext.CoreAssembly?.GetType(typeName, throwOnError: false);
            foreach (string path in metadataPaths)
            {
                if (type is not null)
                {
                    break;
                }

                try
                {
                    type = metadataContext.LoadFromAssemblyPath(path).GetType(typeName, throwOnError: false);
                }
                catch (Exception ex) when (ex is FileLoadException || ex is BadImageFormatException)
                {
                    // Not a .NET assembly, or one whose name is already loaded from another path: not searched.
                }
            }

            return type ?? throw new TypeLoadException($"Type '{typeName}' is not defined in the core library or the project's references.");
        }

        /// <summary>
        /// Finds the license provider named by the <c>LicenseProviderAttribute</c> on a component type or its base
        /// types, read from metadata, and loads the provider as runnable code.
        /// </summary>
        /// <param name="componentType">The licensed component, as a metadata-only type.</param>
        /// <param name="loadContext">Load context that resolves the project's own (non-framework) references.</param>
        /// <returns>The provider type, or null when the component has no license provider.</returns>
        private static Type? FindLicenseProviderType(Type componentType, AssemblyLoadContext loadContext)
        {
            for (Type? current = componentType; current is not null; current = current.BaseType)
            {
                foreach (CustomAttributeData attribute in current.GetCustomAttributesData())
                {
                    if (attribute.AttributeType.FullName != typeof(LicenseProviderAttribute).FullName || attribute.ConstructorArguments.Count == 0)
                    {
                        continue;
                    }

                    object? argument = attribute.ConstructorArguments[0].Value;
                    string? providerName = argument is Type providerMetadataType ? providerMetadataType.AssemblyQualifiedName : argument as string;
                    if (string.IsNullOrEmpty(providerName))
                    {
                        return null;
                    }

                    // A provider from the framework (LicFileLicenseProvider) comes from the running .NET;
                    // any other provider from the project's references.
                    Type? providerType = Type.GetType(providerName, throwOnError: false);
                    int comma = providerType is null ? providerName.IndexOf(',') : -1;
                    if (comma > 0)
                    {
                        Assembly providerAssembly = loadContext.LoadFromAssemblyName(new AssemblyName(providerName.Substring(comma + 1).Trim()));
                        providerType = providerAssembly.GetType(providerName.Substring(0, comma).Trim(), throwOnError: true);
                    }

                    return providerType;
                }
            }

            return null;
        }

        /// <summary>
        /// Writes <c>object[] { cryptoKey, Hashtable(keys) }</c> in the .NET Remoting Binary Format, byte for byte
        /// as the .NET Framework BinaryFormatter writes it for lc.exe.
        /// </summary>
        /// <param name="cryptoKey">The upper-case license target, e.g. <c>MYAPP.EXE</c>.</param>
        /// <param name="savedKeys">License keys by assembly-qualified type name, in insertion order.</param>
        /// <returns>The .licenses file contents.</returns>
        internal static byte[] SerializeLicenses(string cryptoKey, IReadOnlyList<KeyValuePair<string, string?>> savedKeys)
        {
            const byte SerializedStreamHeader = 0x00;
            const byte SystemClassWithMembersAndTypes = 0x04;
            const byte BinaryObjectString = 0x06;
            const byte MemberReference = 0x09;
            const byte ObjectNull = 0x0A;
            const byte MessageEnd = 0x0B;
            const byte ArraySingleObject = 0x10;
            const byte BinaryTypePrimitive = 0x00;
            const byte BinaryTypeSystemClass = 0x03;
            const byte BinaryTypeObjectArray = 0x05;
            const byte PrimitiveSingle = 0x0B;
            const byte PrimitiveInt32 = 0x08;
            const int RootId = 1;
            const int CryptoKeyId = 2;
            const int HashtableId = 3;
            const int KeysId = 4;
            const int ValuesId = 5;

            // A .NET Framework Hashtable grows to the next listed prime at least twice its size
            // whenever an insert finds it at its load limit; its version counts the inserts.
            int hashSize = HashtablePrimes[0];
            for (int count = 0; count < savedKeys.Count; count++)
            {
                if (count >= (int)(HashtableLoadFactor * hashSize))
                {
                    hashSize = GetHashtablePrime(2 * hashSize);
                }
            }

            using MemoryStream stream = new();
            using BinaryWriter writer = new(stream, Encoding.UTF8);

            writer.Write(SerializedStreamHeader);
            writer.Write(RootId);
            writer.Write(-1);
            writer.Write(1);
            writer.Write(0);

            writer.Write(ArraySingleObject);
            writer.Write(RootId);
            writer.Write(2);
            writer.Write(BinaryObjectString);
            writer.Write(CryptoKeyId);
            writer.Write(cryptoKey);
            writer.Write(MemberReference);
            writer.Write(HashtableId);

            writer.Write(SystemClassWithMembersAndTypes);
            writer.Write(HashtableId);
            writer.Write("System.Collections.Hashtable");
            string[] memberNames = { "LoadFactor", "Version", "Comparer", "HashCodeProvider", "HashSize", "Keys", "Values" };
            writer.Write(memberNames.Length);
            foreach (string memberName in memberNames)
            {
                writer.Write(memberName);
            }

            writer.Write(new[] { BinaryTypePrimitive, BinaryTypePrimitive, BinaryTypeSystemClass, BinaryTypeSystemClass, BinaryTypePrimitive, BinaryTypeObjectArray, BinaryTypeObjectArray });
            writer.Write(PrimitiveSingle);
            writer.Write(PrimitiveInt32);
            writer.Write("System.Collections.IComparer");
            writer.Write("System.Collections.IHashCodeProvider");
            writer.Write(PrimitiveInt32);

            writer.Write(HashtableLoadFactor);
            writer.Write(savedKeys.Count);
            writer.Write(ObjectNull);
            writer.Write(ObjectNull);
            writer.Write(hashSize);
            writer.Write(MemberReference);
            writer.Write(KeysId);
            writer.Write(MemberReference);
            writer.Write(ValuesId);

            int nextId = ValuesId + 1;
            writer.Write(ArraySingleObject);
            writer.Write(KeysId);
            writer.Write(savedKeys.Count);
            foreach (KeyValuePair<string, string?> savedKey in savedKeys)
            {
                writer.Write(BinaryObjectString);
                writer.Write(nextId++);
                writer.Write(savedKey.Key);
            }

            writer.Write(ArraySingleObject);
            writer.Write(ValuesId);
            writer.Write(savedKeys.Count);
            foreach (KeyValuePair<string, string?> savedKey in savedKeys)
            {
                if (savedKey.Value is null)
                {
                    writer.Write(ObjectNull);
                    continue;
                }

                writer.Write(BinaryObjectString);
                writer.Write(nextId++);
                writer.Write(savedKey.Value);
            }

            writer.Write(MessageEnd);
            writer.Flush();
            return stream.ToArray();
        }

        /// <summary>
        /// The bucket count a .NET Framework Hashtable picks for at least <paramref name="min"/> buckets (HashHelpers.GetPrime).
        /// </summary>
        /// <param name="min">The smallest acceptable bucket count.</param>
        /// <returns>The first listed prime at least <paramref name="min"/>; past the list, the first prime at least
        /// <paramref name="min"/> whose predecessor is not a multiple of <see cref="HashtableHashPrime"/>.</returns>
        private static int GetHashtablePrime(int min)
        {
            foreach (int prime in HashtablePrimes)
            {
                if (prime >= min)
                {
                    return prime;
                }
            }

            for (int candidate = min | 1; candidate < int.MaxValue; candidate += 2)
            {
                if (IsPrime(candidate) && (candidate - 1) % HashtableHashPrime != 0)
                {
                    return candidate;
                }
            }

            return min;
        }

        /// <summary>
        /// Whether an odd number is prime, by trial division.
        /// </summary>
        /// <param name="candidate">An odd number greater than 1.</param>
        /// <returns>True when no odd number from 3 to its square root divides it.</returns>
        private static bool IsPrime(int candidate)
        {
            int limit = (int)Math.Sqrt(candidate);
            for (int divisor = 3; divisor <= limit; divisor += 2)
            {
                if (candidate % divisor == 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// A design-time license context that records the keys license providers save, the way
        /// <c>System.ComponentModel.Design.DesigntimeLicenseContext</c> does for lc.exe.
        /// </summary>
        private sealed class SavedKeyLicenseContext : LicenseContext
        {
            /// <summary>Saved keys by assembly-qualified type name, in the order they were saved.</summary>
            public List<KeyValuePair<string, string?>> SavedKeys { get; } = [];

            /// <summary>Always design time: providers then create and save the key, as they do under lc.exe.</summary>
            public override LicenseUsageMode UsageMode => LicenseUsageMode.Designtime;

            /// <summary>No key is saved before compiling, so providers always create one.</summary>
            /// <param name="type">The licensed component.</param>
            /// <param name="resourceAssembly">Assembly the runtime would read the key from; not used.</param>
            /// <returns>Always null.</returns>
            public override string? GetSavedLicenseKey(Type type, Assembly? resourceAssembly) => null;

            /// <summary>Records the key a provider saves for a component, replacing an earlier key for the same type.</summary>
            /// <param name="type">The licensed component; its assembly-qualified name is the key's name in the .licenses file.</param>
            /// <param name="key">The design-time license key.</param>
            public override void SetSavedLicenseKey(Type type, string key)
            {
                string typeName = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
                SavedKeys.RemoveAll(saved => saved.Key == typeName);
                SavedKeys.Add(new KeyValuePair<string, string?>(typeName, key));
            }
        }
    }
}

#endif
