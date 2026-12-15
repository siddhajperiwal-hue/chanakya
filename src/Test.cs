using System; using System.IO;
static class T {
    static Random R = new Random(7);
    static float[] Bg(double sec, double lvl) { var b = new float[(int)(sec*16000)]; for (int i=0;i<b.Length;i++) b[i]=(float)((R.NextDouble()*2-1)*lvl); return b; }
    static void Clap(float[] b, double at, double amp, double decay) { int s=(int)(at*16000); for(int i=0;i<9600&&s+i<b.Length;i++){ double t=i/16000.0; b[s+i]+=(float)((R.NextDouble()*2-1)*amp*(Math.Exp(-t/decay)+0.06*Math.Exp(-t/0.09))); } }
    static int Need=2; static int Run(float[] b) { var d=new ClapDetector(); d.Needed=Need; var s=new short[800]; int h=0; for(int o=0;o+800<=b.Length;o+=800){ for(int i=0;i<800;i++) s[i]=(short)Math.Max(-32768,Math.Min(32767,b[o+i]*32767)); if(d.Feed(s,800)>0)h++; } return h; }
    static int fail; static void Check(string n,int got,int want){ bool ok=got==want; if(!ok)fail++; Console.WriteLine((ok?"PASS ":"FAIL ")+n+" got "+got+" want "+want); }
    static float[] Claps(double bg,double amp,params double[] at){ var b=Bg(5,bg); foreach(var a in at) Clap(b,a,amp,0.012); return b; }
    static float[] Music(int seed, double vol, params double[] at) { R=new Random(seed); var b=Bg(6,0.008*vol); for(double x=0.1;x<5.8;x+=0.13+R.NextDouble()*0.2) Clap(b,x,(0.02+R.NextDouble()*0.05)*vol,0.02+R.NextDouble()*0.05); foreach(var a in at) Clap(b,a+(R.NextDouble()-0.5)*0.06,0.10+R.NextDouble()*0.16,0.012); return b; }
    static int Main(string[] a) {
        for (Need=2; Need<=3; Need++) { Console.WriteLine("-- waiting for "+Need);
        foreach (double gap in new[]{0.2,0.35,0.5,0.7}) foreach (double amp in new[]{0.1,0.3,0.9}) Check("double gap "+gap+" amp "+amp, Run(Claps(0.002,amp,1.5,1.5+gap)),Need==2?1:0);
        Check("double, noisy room", Run(Claps(0.02,0.6,1.5,1.95)),Need==2?1:0);
        foreach (double gap in new[]{0.2,0.35,0.5,0.7}) foreach (double amp in new[]{0.1,0.3,0.9}) Check("triple gap "+gap+" amp "+amp, Run(Claps(0.002,amp,1.5,1.5+gap,1.5+2*gap)),(Need==3||gap>0.4)?1:0);
        Check("long applause", Run(Claps(0.002,0.5,1,1.3,1.6,1.9,2.2,2.5,2.8,3.1,3.4,3.7)),0);
        Check("single", Run(Claps(0.002,0.5,1.5)),0);
        Check("too far apart", Run(Claps(0.002,0.5,1.5,3)),0);
        Check("applause", Run(Claps(0.002,0.5,1.2,1.5,1.8,2.1,2.4,2.7)),0);
        Check("silence", Run(Bg(5,0)),0); Check("steady noise", Run(Bg(20,0.1)),0);
        foreach (var f in a) { var raw=File.ReadAllBytes(f); var b=new float[(raw.Length-44)/2]; for(int i=0;i<b.Length;i++) b[i]=BitConverter.ToInt16(raw,44+i*2)/32768f; Check("speech "+b.Length/16000+"s", Run(b),0); }
        }
        var cg = new ClapGate(); cg.Claps(1000); Check("gate: claps alone fire", cg.Ready(1700, false) ? 1 : 0, 1);
        cg = new ClapGate(); cg.Claps(1000); Check("gate: waits while voice is busy", cg.Ready(1700, true) ? 1 : 0, 0); Check("gate: speech cancels", cg.Speech(1900) ? 1 : 0, 1); Check("gate: stays cancelled", cg.Ready(5000, false) ? 1 : 0, 0);
        cg = new ClapGate(); cg.Speech(1000); Check("gate: claps right after speech", cg.Claps(2000) ? 1 : 0, 0); Check("gate: claps later", cg.Claps(4000) ? 1 : 0, 1); Check("gate: constant music only delays", cg.Ready(7100, true) ? 1 : 0, 1);
        Need=3; foreach (double vol in new[]{0.0,0.5,1.0}) { int ok=0, bad=0; for(int k=0;k<300;k++){ double g=0.25+0.0013*k; ok+=Run(Music(k,vol,2,2+g,2+2*g)); bad+=Run(Music(k,vol)); } Console.WriteLine("music x"+vol+": triples heard "+ok+"/300, false "+bad+"/300"); if(ok<200||bad>0) fail++; }
        Console.WriteLine(fail+" failures"); return fail;
    }
}
