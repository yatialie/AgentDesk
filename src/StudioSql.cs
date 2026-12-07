using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentDesk;

// Windows' system SQLite also opens the WAL databases owned by the MCP adapter.
internal sealed class StudioSql : IDisposable {
    const string Dll="winsqlite3";
    const CallingConvention C=CallingConvention.Cdecl;
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string file,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    [DllImport(Dll,CallingConvention=C)] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_prepare_v2(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out IntPtr statement,IntPtr tail);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_bind_text(IntPtr statement,int index,byte[] value,int length,IntPtr destructor);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_bind_int64(IntPtr statement,int index,long value);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_bind_null(IntPtr statement,int index);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_step(IntPtr statement);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_column_count(IntPtr statement);
    [DllImport(Dll,CallingConvention=C)] static extern IntPtr sqlite3_column_name(IntPtr statement,int index);
    [DllImport(Dll,CallingConvention=C)] static extern IntPtr sqlite3_column_text(IntPtr statement,int index);
    [DllImport(Dll,CallingConvention=C)] static extern int sqlite3_column_bytes(IntPtr statement,int index);
    IntPtr db;
    public StudioSql(string file){
        try{Check(sqlite3_open_v2(file,out db,2,IntPtr.Zero));Check(sqlite3_busy_timeout(db,6000));}
        catch{Dispose();throw;}
    }
    void Check(int code){if(code!=0)throw new InvalidOperationException(Marshal.PtrToStringUTF8(sqlite3_errmsg(db)));}
    public List<Dictionary<string,string?>> Query(string sql,params object?[] args){
        Check(sqlite3_prepare_v2(db,sql,-1,out var st,IntPtr.Zero));
        try{
            for(int i=0;i<args.Length;i++){
                if(args[i]==null)Check(sqlite3_bind_null(st,i+1));
                else if(args[i] is int or long)Check(sqlite3_bind_int64(st,i+1,Convert.ToInt64(args[i],CultureInfo.InvariantCulture)));
                else{
                    var bytes=Encoding.UTF8.GetBytes(args[i]!.ToString()!+"\0");
                    Check(sqlite3_bind_text(st,i+1,bytes,bytes.Length-1,new IntPtr(-1)));
                }
            }
            List<Dictionary<string,string?>> rows=[];
            int rc;
            while((rc=sqlite3_step(st))==100){
                var row=new Dictionary<string,string?>();
                for(int i=0;i<sqlite3_column_count(st);i++){
                    var ptr=sqlite3_column_text(st,i);
                    row[Marshal.PtrToStringUTF8(sqlite3_column_name(st,i))!]=ptr==IntPtr.Zero?null:Marshal.PtrToStringUTF8(ptr,sqlite3_column_bytes(st,i));
                }
                rows.Add(row);
            }
            if(rc!=101)Check(rc);
            return rows;
        }finally{sqlite3_finalize(st);}
    }
    public T Transaction<T>(Func<T> work){
        Query("BEGIN IMMEDIATE");
        try{var result=work();Query("COMMIT");return result;}
        catch{Query("ROLLBACK");throw;}
    }
    public void Dispose(){if(db!=IntPtr.Zero){sqlite3_close(db);db=IntPtr.Zero;}}
}
