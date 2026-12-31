using System;
using System.IO;
using System.Text;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record NativeDefinition(string Path,bool Generated,NativeCatalog Catalog);

    // A native catalog for optional workflow authoring; never modifies the profile or transport.
    // Blank selection means a stock, synthetic example, not an actual equipment address mapping.
    internal sealed class NativeDefinitionWorkspace
    {
        private readonly string _root,_folder,_selection,_default; private readonly string? _profilePath,_reference; private const string DefaultChoice="@default";
        private readonly bool _plc,_canonical;
        internal NativeDefinitionWorkspace(string dataFolder,LinkSetup setup,string? profilePath=null)
        {
            _plc=setup.Link.Kind=="mc3e";_canonical=_plc&&setup.Profile.NativeMapBindings is not null;
            if(!_plc&&setup.Link.Kind!="hsms")throw new ArgumentException("PLC/SECS only",nameof(setup));
            _root=Path.GetFullPath(dataFolder); _profilePath=profilePath; _reference=setup.Link.NativeDefinition;
            var key=Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(setup.Key)));
            _folder=Path.Combine(_root,"native-definitions",key);
            _selection=Path.Combine(_folder,"selected.txt");
            _default=Path.Combine(_folder,_plc?"default-plc-map.xml":"default-secs.smd");
        }
        internal string SelectedPath
        {
            get
            {
                if(!File.Exists(_selection)&&!Directory.Exists(_selection))return "";
                return NativeImportFileReader.Read(_selection,".txt").Content;
            }
        }
        internal string DefaultPath=>_default;
        internal string EffectivePath
        {
            get
            {
                if(_canonical)return Path.Combine(Path.GetDirectoryName(_profilePath!)!,_reference!);
                var selected=SelectedPath;
                if(selected==DefaultChoice)return _default;
                if(selected.Length>0)return selected;
                if(string.IsNullOrWhiteSpace(_reference))return _default;
                if(_profilePath is null||!System.Text.RegularExpressions.Regex.IsMatch(_reference!,@"^[a-zA-Z0-9_\-.]{1,150}$")||_reference is "." or "..")
                    throw new InvalidDataException("Invalid profile-relative MAP/SMD filename.");
                return Path.Combine(Path.GetDirectoryName(_profilePath)!,_reference!);
            }
        }
        private void Prepare()
        {
            if(!Directory.Exists(_root))
            {
                string parentRoot=Path.GetDirectoryName(_root)!;
                if(SimulatorWorkspace.LocalFolder(parentRoot) is string parentProblem)throw new InvalidDataException(parentProblem);
                Directory.CreateDirectory(_root);
            }
            if(SimulatorWorkspace.LocalFolder(_root) is string rootError)throw new InvalidDataException(rootError);
            string parent=Path.GetDirectoryName(_folder)!;
            Directory.CreateDirectory(parent);
            if(SimulatorWorkspace.LocalFolder(parent) is string parentError)throw new InvalidDataException(parentError);
            Directory.CreateDirectory(_folder);
            if(SimulatorWorkspace.LocalFolder(_folder) is string folderError)throw new InvalidDataException(folderError);
        }
        private NativeDefinition Read(string path,bool generated)
        {
            var snapshot=_plc?NativeImportFileReader.Read(path,".xml"):NativeImportFileReader.Read(path,".xml",".smd");
            var catalog=_plc?NativeSettingsCatalog.Plc(snapshot.Content,null,null):NativeSettingsCatalog.Secs(snapshot.Content);
            return new(path,generated,catalog);
        }
        private NativeDefinition EnsureDefault()
        {
            Prepare();
            if(!File.Exists(_default))
            {
                var assembly=typeof(NativeDefinitionWorkspace).Assembly;
                using var resource=assembly.GetManifestResourceStream(_plc?"NexaTestBench.DefaultPlcMap":"NexaTestBench.DefaultSecsSmd")
                    ??throw new InvalidDataException("Default template missing.");
                // Publish only a complete new file. Never overwrite a user-edited or existing default.
                string temporary=Path.Combine(_folder,Guid.NewGuid().ToString("N")+".tmp");
                try
                {
                    using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {resource.CopyTo(output);output.Flush(true);}
                    try{File.Move(temporary,_default);}catch(IOException) when(File.Exists(_default)){}
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
            return Read(_default,true);
        }
        internal NativeDefinition Ensure()
        {
            string path=EffectivePath;
            return StringComparer.OrdinalIgnoreCase.Equals(path,_default)?EnsureDefault():Read(path,false);
        }
        internal void Select(string path)
        {
            if(_canonical)throw new InvalidDataException("Canonical MAP is defined by the profile; an override is not allowed.");
            // A malformed existing local selection remains selected. Only an explicit reset may use a default.
            if(SimulatorWorkspace.LocalFile(path,null) is string problem)throw new InvalidDataException(problem);
            WriteSelection(path);
            Read(path,false);
        }
        private void WriteSelection(string path)
        {
            Prepare();
            string temporary=Path.Combine(_folder,Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                File.WriteAllText(temporary,path,new UTF8Encoding(false));
                if(File.Exists(_selection))
                {
                    if(SimulatorWorkspace.LocalFile(_selection,null) is string problem)throw new InvalidDataException(problem);
                    File.Replace(temporary,_selection,null);
                }
                else File.Move(temporary,_selection);
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
        internal void UseDefault()
        {
            if(_canonical)throw new InvalidDataException("Canonical MAP requires its explicit companion, not a default.");
            EnsureDefault(); WriteSelection(DefaultChoice);
        }
    }
}