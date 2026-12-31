using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BarotraumaLegacyRestoration.Engineering;

// The parser emits a closed instruction set. Scripts have no CLR values, objects, imports or reflection.
internal sealed class PanelProgram
{
    internal const int SourceLimit=3072, StringLimit=96, MemoryLimit=24, InstructionLimit=384;
    internal sealed class Fault : Exception { public Fault(string message) : base(message) { } }
    internal readonly record struct Value(string Text)
    {
        public double Number() => double.TryParse(Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && double.IsFinite(n)
            ? n : throw new Fault("number required");
        public bool Truth => !string.IsNullOrEmpty(Text) && Text!="false" && (!double.TryParse(Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) || n!=0);
        public static Value Numeric(double n) => double.IsFinite(n) && Math.Abs(n)<=1e15
            ? new(n.ToString("G14",CultureInfo.InvariantCulture)) : throw new Fault("numeric range");
        public static Value From(string s) => s.Length<=StringLimit ? new(s) : throw new Fault("string limit");
    }
    private sealed record Expr(string Op,string Name,Expr[] Args);
    private sealed record Line(int Number,int Depth,string Text);
    private sealed record Statement(int Number,string Op,string Name,Expr? Expr,List<Statement>? Body=null,List<Statement>? Otherwise=null);
    private sealed record Function(string[] Parameters,List<Statement> Body);
    private static readonly Regex Identifier=new("^[A-Za-z_][A-Za-z_0-9]{0,23}$",RegexOptions.CultureInvariant);
    private readonly Dictionary<string,Function> functions=new(StringComparer.Ordinal);
    private readonly List<Statement> main;
    private readonly List<Line> lines=new();
    private int index;
    private static bool Name(string s)=>Identifier.IsMatch(s);
    internal PanelProgram(string source)
    {
        if(source.Length>SourceLimit)throw new Fault("source limit");
        int number=0;
        foreach(var raw in source.Replace("\r\n","\n").Split('\n')){
            number++;string s=raw.TrimEnd();if(s.Length==0||s.TrimStart().StartsWith("#",StringComparison.Ordinal))continue;
            int indent=s.Length-s.TrimStart(' ').Length;
            if(indent%4!=0 || indent>32 || s.Contains('\t') || s.Length>220)throw new Fault($"line {number}: indentation or line size");
            lines.Add(new(number,indent/4,s.Substring(indent)));
            if(lines.Count>100)throw new Fault("line limit");
        }
        main=Block(0,false);
        if(index!=lines.Count)throw new Fault($"line {lines[index].Number}: unexpected indentation");
    }
    private List<Statement> Block(int depth,bool function)
    {
        var result=new List<Statement>();
        while(index<lines.Count && lines[index].Depth==depth){
            var l=lines[index++];string t=l.Text;
            try{
                if(t.StartsWith("def ")&&t.EndsWith(":")){
                    int open=t.IndexOf('(');if(depth!=0||open<5||!t.EndsWith("):"))throw new Fault("function header");
                    string name=t.Substring(4,open-4).Trim();var args=t.Substring(open+1,t.Length-open-3).Trim();
                    string[] ps=args.Length==0?Array.Empty<string>():args.Split(',').Select(a=>a.Trim()).ToArray();
                    if(!Name(name)||Builtin(name)||ps.Length>4||ps.Any(p=>!Name(p))||ps.Distinct().Count()!=ps.Length||functions.Count>=12||functions.ContainsKey(name))throw new Fault("invalid function");
                    functions.Add(name,new(ps,Child(depth,true)));continue;
                }
                if((t.StartsWith("if ")||t.StartsWith("repeat "))&&t.EndsWith(":")){
                    bool cond=t.StartsWith("if ");int start=cond?3:7;var expr=Parse(t.Substring(start,t.Length-start-1));
                    var body=Child(depth,function);List<Statement>? alt=null;
                    if(cond&&index<lines.Count&&lines[index].Depth==depth&&lines[index].Text=="else:"){index++;alt=Child(depth,function);}
                    result.Add(new(l.Number,cond?"if":"repeat","",expr,body,alt));continue;
                }
                if(t.StartsWith("return ")){
                    if(!function)throw new Fault("return outside function");
                    result.Add(new(l.Number,"return","",Parse(t.Substring(7))));continue;
                }
                var m=Regex.Match(t,@"^([a-zA-Z_]\w{0,23})\s*=(?!=)",RegexOptions.CultureInvariant);
                if(m.Success){string id=m.Groups[1].Value;if(!Name(id))throw new Fault("invalid variable");result.Add(new(l.Number,"set",id,Parse(t.Substring(m.Length))));}
                else result.Add(new(l.Number,"eval","",Parse(t)));
            }catch(Fault e) when(!e.Message.StartsWith("line ",StringComparison.Ordinal)){throw new Fault($"line {l.Number}: {e.Message}");}
        }
        return result;
    }
    private List<Statement> Child(int d,bool f){
        if(index>=lines.Count||lines[index].Depth!=d+1)throw new Fault("indented block required");
        return Block(d+1,f);
    }
    private static readonly Dictionary<string,int> Precedence=new(){{"or",1},{"and",2},{"==",3},{"!=",3},{"<",3},{">",3},{"<=",3},{">=",3},{"+",4},{"-",4},{"*",5},{"/",5},{"%",5}};
    private static Expr Parse(string input){
        var tokens=new List<string>();
        for(int i=0;i<input.Length;){
            char c=input[i++];if(char.IsWhiteSpace(c))continue;
            if(c=='#')break;
            if(c=='"'||c=='\''){
                var b=new StringBuilder();bool closed=false;
                while(i<input.Length){char n=input[i++];if(n==c){closed=true;break;}if(n=='\\'){if(i==input.Length)break;n=input[i++];if(n!=c&&n!='\\')throw new Fault("invalid escape");}b.Append(n);}
                if(!closed||b.Length>StringLimit)throw new Fault("invalid string");tokens.Add("\""+b);continue;
            }
            if(char.IsAsciiLetterOrDigit(c)||c=='_'||c=='.'){
                int start=i-1;while(i<input.Length && (char.IsAsciiLetterOrDigit(input[i])||input[i]=='_'||input[i]=='.'))i++;
                tokens.Add(input.Substring(start,i-start));continue;
            }
            string op=c.ToString();if(i<input.Length&&input[i]=='='&&"<>!=".Contains(c)){i++;op+="=";}
            if(!"(),+-*/%<>!=".Contains(c))throw new Fault("unexpected character");tokens.Add(op);
        }
        if(tokens.Count>96)throw new Fault("expression limit");int at=0;
        bool Take(string t){if(at>=tokens.Count||tokens[at]!=t)return false;at++;return true;}
        Expr Read(int min,int depth){
            if(depth>16||at>=tokens.Count)throw new Fault("incomplete or deep expression");
            string t=tokens[at++];Expr left;
            if(t=="("){left=Read(0,depth+1);if(!Take(")"))throw new Fault("missing )");}
            else if(t is "-" or "not" or "+")left=new("unary",t,new[]{Read(6,depth+1)});
            else if(t.StartsWith("\""))left=new("literal",t.Substring(1),Array.Empty<Expr>());
            else if(t is "true" or "false")left=new("literal",t,Array.Empty<Expr>());
            else if(double.TryParse(t,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number))left=new("literal",Value.Numeric(number).Text,Array.Empty<Expr>());
            else if(Name(t)){
                if(Take("(")){var args=new List<Expr>();if(!Take(")")){do{if(args.Count>=4)throw new Fault("argument limit");args.Add(Read(0,depth+1));}while(Take(","));if(!Take(")"))throw new Fault("missing )");}left=new("call",t,args.ToArray());}
                else left=new("variable",t,Array.Empty<Expr>());
            }else throw new Fault("expected value");
            while(at<tokens.Count&&Precedence.TryGetValue(tokens[at],out int prec)&&prec>=min){
                string op=tokens[at++];left=new("binary",op,new[]{left,Read(prec+1,depth+1)});
            }return left;
        }
        var result=Read(0,0);if(at!=tokens.Count)throw new Fault("unexpected token");return result;
    }
    private static bool Builtin(string n)=>n is "read" or "write" or "remember" or "recall" or "seconds" or "timer";
    internal sealed record Result(Dictionary<string,string> Memory,Dictionary<string,string> Outputs);
    internal Result Execute(IReadOnlyDictionary<string,string> inputs,IReadOnlyDictionary<string,string> saved,double clock)
    {
        var mem=new Dictionary<string,string>(saved);var outputs=new Dictionary<string,string>();var active=new HashSet<string>();
        int budget=InstructionLimit,line=0;
        void Step(){if(--budget<0)throw new Fault("instruction budget");}
        string Key(Value v){if(!Name(v.Text))throw new Fault("invalid channel or memory name");return v.Text;}
        void Store(Dictionary<string,string> map,string key,string v,int limit){if(!map.ContainsKey(key)&&map.Count>=limit)throw new Fault("entry limit");map[key]=v;}
        Value Eval(Expr x,Dictionary<string,Value> vars){
            Step();if(x.Op=="literal")return new(x.Name);
            if(x.Op=="variable")return vars.TryGetValue(x.Name,out var v)?v:throw new Fault("unknown "+x.Name);
            if(x.Op=="unary"){var a=Eval(x.Args[0],vars);return x.Name=="not"?new(a.Truth?"false":"true"):Value.Numeric(x.Name=="-"?-a.Number():a.Number());}
            if(x.Op=="binary"){
                var a=Eval(x.Args[0],vars);
                if(x.Name=="and"&&!a.Truth)return new("false");if(x.Name=="or"&&a.Truth)return new("true");
                var b=Eval(x.Args[1],vars);
                bool same=double.TryParse(a.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double an)&&double.TryParse(b.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double bn)?an==bn:a.Text==b.Text;
                Value Bool(bool flag)=>new(flag?"true":"false");
                return x.Name switch{
                    "and" or "or"=>Bool(b.Truth),"=="=>Bool(same),"!="=>Bool(!same),">"=>Bool(a.Number()>b.Number()),"<"=>Bool(a.Number()<b.Number()),">="=>Bool(a.Number()>=b.Number()),"<="=>Bool(a.Number()<=b.Number()),
                    "+"=>Value.Numeric(a.Number()+b.Number()),"-"=>Value.Numeric(a.Number()-b.Number()),"*"=>Value.Numeric(a.Number()*b.Number()),"/"=>Value.Numeric(a.Number()/b.Number()),"%"=>Value.Numeric(a.Number()%b.Number()),_=>throw new Fault("operator")};
            }
            var args=x.Args.Select(a=>Eval(a,vars)).ToArray();int n=args.Length;
            if(x.Name=="read"&&n==1)return Value.From(inputs.TryGetValue(Key(args[0]),out var signal)?signal:"0");
            if(x.Name=="write"&&n==2){Store(outputs,Key(args[0]),args[1].Text,8);return args[1];}
            if(x.Name=="recall"&&n==1)return Value.From(mem.TryGetValue(Key(args[0]),out var stored)?stored:"0");
            if(x.Name=="remember"&&n==2){Store(mem,Key(args[0]),args[1].Text,MemoryLimit);return args[1];}
            if(x.Name=="seconds"&&n==0)return Value.Numeric(clock);
            if(x.Name=="timer"&&n==1)return Value.Numeric(Math.Floor(clock/Math.Clamp(args[0].Number(),.2,86400)));
            if(!functions.TryGetValue(x.Name,out var f)||f.Parameters.Length!=n)throw new Fault("function or argument count: "+x.Name);
            if(active.Count>=6||!active.Add(x.Name))throw new Fault("recursion or call depth");
            try{var local=new Dictionary<string,Value>();for(int i=0;i<n;i++)local[f.Parameters[i]]=args[i];return Run(f.Body,local)??new Value("0");}
            finally{active.Remove(x.Name);}
        }
        Value? Run(List<Statement> stmts,Dictionary<string,Value> vars){
            foreach(var s in stmts){line=s.Number;Step();var v=Eval(s.Expr!,vars);
                switch(s.Op){
                    case "return":return v;
                    case "set":if(!vars.ContainsKey(s.Name)&&vars.Count>=32)throw new Fault("variable limit");vars[s.Name]=v;break;
                    case "if":var branch=v.Truth?s.Body:s.Otherwise;if(branch!=null&&Run(branch,vars) is Value ret)return ret;break;
                    case "repeat":double count=v.Number();if(count!=Math.Truncate(count)||count<0||count>32)throw new Fault("repeat range 0..32");
                        for(int i=0;i<(int)count;i++){Step();if(Run(s.Body!,vars) is Value back)return back;}break;
                }
            }return null;
        }
        try{Run(main,new());return new(mem,outputs);}catch(Fault e){throw new Fault($"line {line}: {e.Message}");}
    }
}
