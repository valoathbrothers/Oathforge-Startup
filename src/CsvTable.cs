using System.Collections.Generic;
using System.Text;
using Table = System.Collections.Generic.List<System.Collections.Generic.List<string>>;

namespace Oathforge
{
    // The supported loader consumes the header with ReadLine. Its body uses LF
    // as the record delimiter and preserves a CR in the final field. Do not trim
    // or select columns here. Those choices still belong to Localization.LoadCSV.
    internal static class CsvTable
    {
        internal static Table Read(string source)
        {
            if(source==null || source.Length>6*1024*1024)return null;
            int start=0;
            while(start<source.Length && source[start]!='\r' && source[start]!='\n')++start;
            if(start>=source.Length)return null;
            if(source[start++]=='\r' && start<source.Length && source[start]=='\n')++start;

            var result=new Table();
            var row=new List<string>();
            int marks=0, cells=0;
            bool quoted=false;
            for(int pos=start;pos<=source.Length;pos++)
            {
                bool end=pos==source.Length;
                if(!end)
                {
                    char c=source[pos];
                    if(c=='"')
                    {
                        ++marks;
                        if(quoted && pos+1<source.Length && source[pos+1]=='"')
                        {
                            ++marks;
                            ++pos;
                        }
                        else quoted=!quoted;
                        continue;
                    }
                    if(quoted || (c!=',' && c!='\n'))continue;
                }
                if(quoted || ++cells>512*1024 || row.Count>=1024 || result.Count>=32768)return null;
                int size=pos-start;
                string value;
                if(marks==0)value=size==0?"":source.Substring(start,size);
                else if(marks==2 && source[start]=='"' && source[pos-1]=='"')
                    value=source.Substring(start+1,size-2);
                else value=Unquote(source,start,pos);
                row.Add(value);
                if(end || source[pos]=='\n')
                {
                    result.Add(row);
                    if(!end)row=new List<string>(row.Count<=64 ? row.Count : 0);
                }
                marks=0;
                start=pos+1;
            }
            return result;
        }

        private static string Unquote(string source,int start,int stop)
        {
            var field=new StringBuilder(stop-start);
            bool inside=false;
            int run=start;
            for(int pos=start;pos<stop;pos++)
            {
                if(source[pos]!='"')continue;
                field.Append(source,run,pos-run);
                if(inside && pos+1<stop && source[pos+1]=='"')
                {
                    field.Append('"');
                    ++pos;
                }
                else inside=!inside;
                run=pos+1;
            }
            return field.Append(source,run,stop-run).ToString();
        }
    }
}
