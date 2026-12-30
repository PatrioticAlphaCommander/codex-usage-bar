using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
namespace CodexUsageBar {
// Optional local service tier lookup. Only SQLITE_OPEN_READONLY is used.
static class TierLog {
    const string Library="winsqlite3.dll";
    const int Done=101, Row=100;
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern long sqlite3_column_int64(IntPtr st,int col);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_busy_timeout(IntPtr db,int milliseconds);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_prepare16_v2(IntPtr db,[MarshalAs(UnmanagedType.LPWStr)]string sql,int length,out IntPtr statement,IntPtr tail);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_step(IntPtr st);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_finalize(IntPtr st);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_column_text16(IntPtr st,int col);

    static void Check(int rc){if(rc!=0)throw new IOException("tier lookup unavailable");}
    // Only return validated thread/turn/model/tier columns. The SQLite query
    // projects them inside the source database; no feedback message leaves it.
    internal static long Feedback(string path,long cursor,Action<string,string,string,string> accept) {
        if(!File.Exists(path))return cursor;
        IntPtr source=IntPtr.Zero,st=IntPtr.Zero;
        try {
            Check(sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out source,1,IntPtr.Zero));
            Check(sqlite3_busy_timeout(source,300));
            Check(sqlite3_prepare16_v2(source,"SELECT coalesce(max(id),0) FROM logs",-1,out st,IntPtr.Zero));
            int result=sqlite3_step(st);if(result!=Row)Check(result);
            long end=sqlite3_column_int64(st,0);sqlite3_finalize(st);st=IntPtr.Zero;
            if(cursor>end)cursor=0;
            if(end==cursor)return end;
            const string sql="SELECT thread_id,substr(body,instr(body,'turn_id=')+8,36),"+
                "substr(model,1,instr(model||' ',' ')-1),CASE WHEN instr(body,'\"service_tier\":\"priority\"')>0 OR instr(body,'\"service_tier\":\"fast\"')>0 THEN 'fast' "+
                "WHEN instr(body,'\"service_tier\":\"default\"')>0 OR instr(body,'\"service_tier\":\"standard\"')>0 THEN 'standard' "+
                "WHEN instr(body,'\"service_tier\":\"ultrafast\"')>0 THEN 'ultrafast' END "+
                "FROM (SELECT thread_id,feedback_log_body AS body,substr(feedback_log_body,instr(feedback_log_body,'model=')+6,72) AS model "+
                "FROM logs WHERE target='feedback_tags' AND id>{0} AND id<={1}) WHERE instr(body,'turn_id=')>0 AND instr(body,'model=gpt-')>0 AND instr(body,'\"service_tier\":')>0 ORDER BY 1";
            string query=String.Format(System.Globalization.CultureInfo.InvariantCulture,sql,cursor,end);
            Check(sqlite3_prepare16_v2(source,query,-1,out st,IntPtr.Zero));
            while((result=sqlite3_step(st))==Row) {
                string thread=Marshal.PtrToStringUni(sqlite3_column_text16(st,0)),turn=Marshal.PtrToStringUni(sqlite3_column_text16(st,1)),
                    model=Marshal.PtrToStringUni(sqlite3_column_text16(st,2)),tier=Marshal.PtrToStringUni(sqlite3_column_text16(st,3));
                Guid ownerId,turnId;
                if(tier!=null&&Guid.TryParseExact(thread,"D",out ownerId)&&Guid.TryParseExact(turn,"D",out turnId)&&
                    model!=null&&System.Text.RegularExpressions.Regex.IsMatch(model,@"^gpt-[A-Za-z0-9._-]+$"))
                    accept(thread,turn,model,tier);
            }
            if(result!=Done)Check(result);
            return end;
        } finally {if(st!=IntPtr.Zero)sqlite3_finalize(st);if(source!=IntPtr.Zero)sqlite3_close(source);}
    }
}
}
