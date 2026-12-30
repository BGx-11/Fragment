using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Fragment
{
    // Subset of the 7-Zip 26.06 SDK ABI (IStream.h, IArchive.h, IPassword.h).
    // Opening our own streams lets us account for the actual data dependencies
    // of solid blocks, including all volume headers and decoder read-ahead.
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000300030000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInput
    {
        [PreserveSig] int Read(IntPtr data, uint size, IntPtr count);
        [PreserveSig] int Seek(long offset, uint origin, IntPtr result);
    }
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000300020000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOutput
    {
        [PreserveSig] int Write(IntPtr data, uint size, IntPtr count);
    }
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000600100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOpening
    {
        [PreserveSig] int Total(IntPtr files, IntPtr bytes);
        [PreserveSig] int Completed(IntPtr files, IntPtr bytes);
    }
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000600300000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IVolumes
    {
        [PreserveSig] int Property(uint id, IntPtr value);
        [PreserveSig] int Volume([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Interface)] out IInput stream);
    }
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000500100000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISecret
    {
        [PreserveSig] int Password([MarshalAs(UnmanagedType.BStr)] out string password);
    }
    [ComVisible(true), Guid("23170F69-40C1-278A-0000-000600200000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExtracting
    {
        [PreserveSig] int Total(ulong bytes);
        [PreserveSig] int Completed(IntPtr bytes);
        [PreserveSig] int Output(uint index, [MarshalAs(UnmanagedType.Interface)] out IOutput stream, int mode);
        [PreserveSig] int Prepare(int mode);
        [PreserveSig] int Result(int result);
    }
    [ComImport, Guid("23170F69-40C1-278A-0000-000600600000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IReader
    {
        [PreserveSig] int Open(IInput stream, IntPtr maxStart, IOpening opener);
        [PreserveSig] int Close();
        [PreserveSig] int Count(out uint count);
        [PreserveSig] int Property(uint index, uint id, IntPtr value);
        [PreserveSig] int Extract(IntPtr indices, uint count, int test, IExtracting extraction);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Decoder : IOpening, IVolumes, IExtracting, ISecret, IOutput
    {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr LoadLibraryEx(string name, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Ansi, ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr dll, string name);
        [DllImport("ole32.dll")] static extern int PropVariantClear(IntPtr prop);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int Factory(ref Guid cls, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IReader reader);
        static readonly Lazy<Factory> factory = new Lazy<Factory>(() =>
        {
            Engine.Install();
            var dll = LoadLibraryEx(Path.Combine(Engine.Home,"7z.dll"),IntPtr.Zero,0x900);
            if (dll==IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            var create = GetProcAddress(dll,"CreateObject");
            if (create==IntPtr.Zero) throw new Problem("The installed archive reader is incompatible.");
            return (Factory)Marshal.GetDelegateForFunctionPointer(create,typeof(Factory));
        });

        const int Abort = unchecked((int)0x80004004);
        readonly Recovery job;
        readonly IList<FileStream> sources;
        readonly CancellationToken token;
        readonly string pass;
        readonly Dictionary<string,int> byName = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        readonly byte[] output = new byte[262144];
        readonly byte[] input = new byte[262144];
        readonly object gate = new object();
        string current;
        string[] names;
        Exception failure;
        bool stopped;
        internal Action<int,long,byte[],int> ReadPages;
        internal Action<string> Start;
        internal Func<byte[],int,bool> Data;
        internal Action End;
        internal Decoder(Recovery job,IList<FileStream> sources,string pass,CancellationToken token)
        {
            this.job=job; this.sources=sources; this.pass=pass; this.token=token;
            current=job.First;
            for(int i=0;i<job.Parts.Count;i++) byName.Add(job.Parts[i].Name,i);
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public sealed class Input : IInput
        {
            readonly Decoder owner;
            readonly int first, last;
            readonly long length;
            long position;

            internal Input(Decoder owner, int first, int last)
            {
                this.owner=owner; this.first=first; this.last=last;
                for(int i=first;i<=last;++i) length+=owner.job.Parts[i].Length;
            }

            public int Seek(long offset,uint origin,IntPtr result)
            {
                try
                {
                    long next=checked((origin==0 ? 0 : origin==1 ? position : length)+offset);
                    if(next<0 || origin>2) return 1;
                    position=next;
                    if(result!=IntPtr.Zero) Marshal.WriteInt64(result,next);
                    return 0;
                }
                catch(Exception e){return owner.Fail(e);}
            }

            public int Read(IntPtr data,uint size,IntPtr count)
            {
                try
                {
                    lock(owner.gate)
                    {
                        if(count!=IntPtr.Zero) Marshal.WriteInt32(count,0);
                        owner.token.ThrowIfCancellationRequested();
                        if(position>=length || size==0) return 0;
                        long local=position;
                        int part=first;
                        while(part<last && local>=owner.job.Parts[part].Length)
                            local-=owner.job.Parts[part++].Length;
                        var stream=owner.sources[part];
                        stream.Position=local;
                        int n=stream.Read(owner.input,0,(int)Math.Min(size,(uint)owner.input.Length));
                        if(n<=0) throw new EndOfStreamException();
                        owner.ReadPages(part,local,owner.input,n);
                        Marshal.Copy(owner.input,0,data,n);
                        position+=n;
                        if(count!=IntPtr.Zero) Marshal.WriteInt32(count,n);
                        return 0;
                    }
                }
                catch(Exception e){return owner.Fail(e);}
            }
        }

        int Fail(Exception e){if(failure==null) failure=e; return Abort;}
        int Status(){return token.IsCancellationRequested||failure!=null||stopped ? Abort:0;}
        int IOpening.Total(IntPtr files,IntPtr bytes){return Status();}
        int IOpening.Completed(IntPtr files,IntPtr bytes){return Status();}
        int IExtracting.Total(ulong bytes){return Status();}
        int IExtracting.Completed(IntPtr bytes){return Status();}
        int IExtracting.Prepare(int mode){return Status();}
        int ISecret.Password(out string password)
        {
            password=pass;
            return pass==null ? Fail(new Problem("Enter the archive password.",true)) : Status();
        }
        int IVolumes.Property(uint id, IntPtr value)
        {
            if(id==4) { Marshal.WriteInt16(value,8); Marshal.WriteIntPtr(value,8,Marshal.StringToBSTR(current)); }
            if(id==7) { Marshal.WriteInt16(value,21); Marshal.WriteInt64(value,8,job.Parts[byName[current]].Length); }
            return Status();
        }
        int IVolumes.Volume(string name,out IInput stream)
        {
            stream=null;
            int i;
            if (name==null || !byName.TryGetValue(name,out i)) return 1;
            current=name; stream=new Input(this,i,i); return Status();
        }
        int IExtracting.Output(uint index,out IOutput stream,int mode)
        {
            stream=null;
            if(Status()!=0) return Abort;
            try
            {
                if(mode!=0 || index>=names.Length) throw new Problem("Unsupported archive stream order.");
                Start(names[index]);
                stream=this;
                return 0;
            }
            catch(Exception e){return Fail(e);}
        }
        int IExtracting.Result(int result)
        {
            if(Status()!=0) return Abort;
            try
            {
                if(result!=0) throw new Problem(result==9 ? "Check your password." : "The archive failed its data check.",result==9);
                End(); return 0;
            }
            catch(Exception e){return Fail(e);}
        }
        int IOutput.Write(IntPtr data,uint size,IntPtr count)
        {
            try
            {
                if(Status()!=0) return Abort;
                int processed=0;
                while(processed<size)
                {
                    token.ThrowIfCancellationRequested();
                    int n=(int)Math.Min(size-processed,output.Length);
                    Marshal.Copy(IntPtr.Add(data,processed),output,0,n);
                    if(!Data(output,n)){stopped=true;return Abort;}
                    processed+=n;
                }
                if(count!=IntPtr.Zero) Marshal.WriteInt32(count,processed);
                return 0;
            }
            catch(Exception e){return Fail(e);}
        }

        static string Member(IReader reader,uint i)
        {
            IntPtr p=Marshal.AllocCoTaskMem(24);
            Marshal.WriteInt16(p,0);
            try
            {
                if(reader.Property(i,3,p)!=0 || Marshal.ReadInt16(p)!=8)
                    throw new Problem("A member has no recoverable path.");
                return Marshal.PtrToStringBSTR(Marshal.ReadIntPtr(p,8));
            }
            finally{PropVariantClear(p);Marshal.FreeCoTaskMem(p);}
        }

        internal void Decode(string kind)
        {
            string code;
            switch(kind.ToLowerInvariant())
            {
                case "7z": code="07"; break;
                case "zip": code="01"; break;
                case "rar": code="03"; break;
                case "rar5": code="cc"; break;
                case "tar": code="ee"; break;
                default: throw new Problem("Use normal extraction for this format.");
            }
            var cls=new Guid("23170f69-40c1-278a-1000-000110"+code+"0000");
            var iid=typeof(IReader).GUID;
            IReader reader;
            if(factory.Value(ref cls,ref iid,out reader)!=0 || reader==null) throw new Problem("Cannot open this decoder.");
            try
            {
                int start=byName[current];
                bool split=System.Text.RegularExpressions.Regex.IsMatch(current,@"\.\d{3,8}$");
                int hr=reader.Open(new Input(this,start,split?sources.Count-1:start),IntPtr.Zero,this);
                token.ThrowIfCancellationRequested();
                if(failure!=null) throw failure;
                if(hr!=0) throw new Problem("Cannot reopen this archive layout. Check the parts and password.",pass!=null);
                uint count;
                if(reader.Count(out count)!=0 || count>250001) throw new Problem("Invalid archive listing.");
                names=new string[count];
                for(uint i=0;i<count;++i) names[i]=Member(reader,i);
                hr=reader.Extract(IntPtr.Zero,uint.MaxValue,0,this);
                token.ThrowIfCancellationRequested();
                if(failure!=null) throw failure;
                if(hr!=0 && !stopped) throw new Problem("The decoder could not finish its data check.");
            }
            finally
            {
                reader.Close();
                Marshal.FinalReleaseComObject(reader);
                GC.KeepAlive(this);
            }
        }
    }
}
