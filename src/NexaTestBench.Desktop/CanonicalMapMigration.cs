using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record CanonicalMapDraft(ProfileDraft Draft,Profile Profile);
    internal static class CanonicalMapMigration
    {
        internal static CanonicalMapDraft Build(Profile profile,string linkId,NativeMapBindingSource source,NativeCatalog catalog,IReadOnlyList<NativeCatalogRow> chosen)
        {
            if(profile.FlowLocalOnly||profile.IsHistoricalNativeMapSnapshot)throw new InvalidDataException("Use an editable profile, not historical or local flow evidence.");
            if(profile.Links.Count(l=>l.Signals)!=1||!profile.Links.Any(l=>l.Id==linkId&&l.Signals&&l.Kind=="mc3e"))
                throw new InvalidDataException("Canonical MAP v1 supports exactly one MC3E signal link.");
            if(source.LinkId!=linkId||chosen.Count>5000)throw new InvalidDataException("Exact MAP link selection required.");
            var references=new Dictionary<string,NativeMapBindingReference>(StringComparer.Ordinal);
            var catalogCandidates=catalog.Rows.Where(r=>r.MapBlock is not null&&r.MapItem is not null&&(r.CanImport||r.DuplicateAddress)).ToArray();
            if(profile.NativeMapBindings is { } prior)
            {
                if(!prior.IsCurrent(new[]{source}))throw new InvalidDataException("Existing canonical MAP revision differs. Explicitly reload first.");
                foreach(var f in prior.Fields)references.Add(f.Alias,new NativeMapBindingReference(f.Alias,linkId,source.DeviceId,f.Block,f.Item,f.Kind,f.ReadOnly));
            }
            else
            {
                // Match existing semantic definitions, not names or text alone. A matching
                // exact Block.Item identity can disambiguate; otherwise an explicit chosen
                // identity or one unique catalog match is required. Never guess new values.
                foreach(var pair in profile.Signals)
                    Match(pair.Key,new PlcItemDefinition(pair.Value,"BIT",1),NativeMapBindingKind.Signal);
                foreach(var pair in profile.PlcItems)
                    Match(pair.Key,pair.Value,NativeMapBindingKind.Typed);
            }
            foreach(var row in chosen)
            {
                if(!row.CanImport||row.MapBlock is null||row.MapItem is null)throw new InvalidDataException("Selected MAP item is not runnable.");
                var kind=row.PlcItemJson is null?NativeMapBindingKind.Signal:NativeMapBindingKind.Typed;
                var candidate=new NativeMapBindingReference(row.Name,linkId,source.DeviceId,row.MapBlock,row.MapItem,kind,row.ReadOnlyAlias);
                if(references.TryGetValue(row.Name,out var priorRef)&&priorRef.Kind==NativeMapBindingKind.Typed&&kind==NativeMapBindingKind.Signal&&priorRef.Block==row.MapBlock&&priorRef.Item==row.MapItem)continue;
                if(references.TryGetValue(row.Name,out priorRef)&&priorRef!=candidate)
                    throw new InvalidDataException("Selected MAP alias conflicts with the existing exact binding: "+row.Name);
                references[row.Name]=candidate;
            }
            if(references.Count==0)throw new InvalidDataException("Choose one or more native MAP tags.");
            // Validate final complete set once: exact raw MAP, all ambiguity, overlap, native
            // representation/width, and existing scenario reference/value checks.
            var snapshot=NativeMapBindingResolver.Capture(references.Values,new[]{source});
            foreach(var field in snapshot.Fields)
            {
                if(profile.NativeMapBindings is not null)break;
                if(profile.Signals.TryGetValue(field.Alias,out var bit)&&!field.MatchesLegacySignal(bit)||
                    profile.PlcItems.TryGetValue(field.Alias,out var typed)&&!field.MatchesLegacyTyped(typed))
                    throw new InvalidDataException("Native MAP semantics differ from the legacy declaration: "+field.Alias);
            }
            var draft=ProfileDraft.Read(profile.Written)??throw new InvalidDataException("Cannot edit source profile.");
            draft.Change(()=>
            {
                draft.Root["id"]="native-map-"+Guid.NewGuid().ToString("N");
                draft.Root["name"]=profile.Name+" (MAP reference)";
                var link=draft.Root["links"]!.AsArray().Single(n=>(string?)n!["id"]==linkId)!;
                link["nativeDefinition"]=source.MapIdentity;
                draft.Root.Remove("signals");draft.Root.Remove("plcItems");
                var rows=new JsonArray();
                foreach(var reference in references.Values.OrderBy(r=>r.Alias,StringComparer.Ordinal))
                {
                    var node=new JsonObject{["alias"]=reference.Alias,["linkId"]=reference.LinkId,["deviceId"]=reference.DeviceId,
                        ["block"]=reference.Block,["item"]=reference.Item,["kind"]=reference.Kind==NativeMapBindingKind.Signal?"signal":"typed"};
                    if(reference.ReadOnly)node["readOnly"]=true;
                    rows.Add(node);
                }
                draft.Root["nativePlcBindings"]=new JsonObject{["version"]=1,["references"]=rows};
            });
            var read=ProfileFile.ReadWithNativeMap(draft.Written,new[]{source});
            if(read.Profile is not { } validated)throw new InvalidDataException(string.Join("\n",read.Problems));
            return new CanonicalMapDraft(draft,validated);

            void Match(string alias,PlcItemDefinition legacy,NativeMapBindingKind kind)
            {
                if(legacy.ValidationError is not null)throw new InvalidDataException("Repair invalid legacy definition before migration: "+alias);
                var candidates=catalogCandidates.Where(r=>Equivalent(legacy,r,kind)).ToArray();
                var exact=candidates.Where(r=>r.Name==alias).ToArray();
                var selected=candidates.Where(r=>chosen.Any(c=>c.MapBlock==r.MapBlock&&c.MapItem==r.MapItem)).ToArray();
                var match=exact.Length==1?exact[0]:exact.Length==0&&selected.Length==1?selected[0]:exact.Length==0&&candidates.Length==1?candidates[0]:null;
                if(match is null)throw new InvalidDataException("Select the exact native MAP tag for legacy alias (no unique semantic match): "+alias);
                references.Add(alias,new NativeMapBindingReference(alias,linkId,source.DeviceId,match.MapBlock!,match.MapItem!,kind,legacy.ReadOnly));
            }
        }
        private static bool Equivalent(PlcItemDefinition old,NativeCatalogRow row,NativeMapBindingKind kind)
        {
            PlcItemDefinition candidate;
            if(kind==NativeMapBindingKind.Signal)
            {
                if(row.PlcItemJson is not null)return false;
                candidate=new PlcItemDefinition(row.Address,"BIT",1);
            }
            else
            {
                if(row.PlcItemJson is not string json)return old.IsBitDevice&&old.Points==1&&Equivalent(old,row,NativeMapBindingKind.Signal);
                var node=JsonNode.Parse(json)!;
                candidate=new PlcItemDefinition((string)node["address"]!,(string)node["representation"]!,(int)node["points"]!,(double?)node["multiplier"]??1,old.ReadOnly);
            }
            return candidate.ValidationError is null&&old.DeviceCode==candidate.DeviceCode&&old.PhysicalStart==candidate.PhysicalStart&&
                old.Points==candidate.Points&&old.Representation==candidate.Representation&&old.Multiplier.Equals(candidate.Multiplier);
        }
    }
}
