using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Fragment
{
    internal sealed class OutputMember
    {
        internal string Name, Id;
        internal long Offset, Length;
        internal bool Folder;
    }

    // Input pages are numbered within each volume. A byte records the earliest
    // output batch for which the decoder accessed the page. 255 means unused.
    // A page can be released once its batch and everything after it is safe.
    internal sealed class LocalPlan
    {
        internal const int Page = 65536;
        internal string Kind;
        internal bool Locked;
        internal int Remaining;
        internal long Unit;
        internal long Estimate;
        internal readonly List<byte[]> Uses = new List<byte[]>();
        internal readonly List<byte[]> Hashes = new List<byte[]>();
        internal readonly List<OutputMember> Members = new List<OutputMember>();

        internal static int Pages(long n) { return checked((int)((n - 1) / Page + 1)); }

        internal long End(int index, long total) { return index == Hashes.Count ? total : checked(index * Unit); }

        internal void Save(BinaryWriter w)
        {
            w.Write(Engine.Version); w.Write(Kind); w.Write(Locked);
            w.Write(Remaining); w.Write(Unit);
            w.Write(Hashes.Count);
            foreach (var h in Hashes) w.Write(h);
            w.Write(Members.Count);
            foreach (var m in Members)
            {
                w.Write(m.Name); w.Write(m.Id); w.Write(m.Offset); w.Write(m.Length); w.Write(m.Folder);
            }
            foreach (var use in Uses) w.Write(use);
        }

        internal static LocalPlan Load(BinaryReader r, Recovery job)
        {
            if (r.ReadString() != Engine.Version) throw new InvalidDataException("The original archive reader is required.");
            var plan = new LocalPlan { Kind=r.ReadString(), Locked=r.ReadBoolean(), Remaining=r.ReadInt32(), Unit=r.ReadInt64() };
            int n=r.ReadInt32();
            if (n<1 || n>254 || plan.Remaining<0 || plan.Remaining>n || plan.Unit<=0 ||
                (job.Expanded-1)/plan.Unit + 1 != n) throw new InvalidDataException();
            for(int i=0;i<n;i++) plan.Hashes.Add(r.ReadBytes(32));
            int count=r.ReadInt32();
            if(count<1 || count>250000) throw new InvalidDataException();
            for(int i=0;i<count;i++)
                plan.Members.Add(new OutputMember {
                    Name=Paths.Relative(r.ReadString()), Id=r.ReadString(), Offset=r.ReadInt64(),
                    Length=r.ReadInt64(), Folder=r.ReadBoolean()
                });
            foreach (var part in job.Parts)
            {
                int length=Pages(part.Length);
                var use=r.ReadBytes(length);
                if(use.Length!=length) throw new InvalidDataException();
                plan.Uses.Add(use);
            }
            return plan;
        }

        internal IEnumerable<OutputMember> Files
        {
            get { return Members.Where(m=>!m.Folder && m.Length>0).OrderBy(m=>m.Offset); }
        }
    }
}
