#requires -Version 7.4
# Exercise the actual UI clock without the game, Unity or any desktop input.
$ErrorActionPreference = 'Stop'
$rail = Get-Content -LiteralPath "$PSScriptRoot/TitleRail.cs" -Raw
$source = $rail.Substring($rail.IndexOf('internal struct PaperTravel'))
$source = $source.Substring(0,$source.IndexOf('[SupportedOSPlatform'))
$seats = Get-Content -LiteralPath "$PSScriptRoot/Presentation.cs" -Raw
$seats = $seats.Substring($seats.IndexOf('internal struct SeatDisplay'))
$source += $seats.Substring(0,$seats.IndexOf('[SupportedOSPlatform'))
$cases = @"
public static class CheckPaper
{
    private static void Check(bool ok) { if (!ok) throw new Exception("Paper motion"); }
    public static int Run()
    {
        int cases=0;
        foreach (int fps in new[]{10,15,20,24,30,45,60,75,90,120,144,165,240})
        {
            float dt=1f/fps;
            var p = new PaperTravel();
            Check(!p.CanRead && p.AtRest && p.Ease==0);
            foreach (bool open in new[]{true,false,true,false})
            {
                p.Opening=open;
                int n=0;
                while (!p.AtRest && n<fps+10)
                {
                    ++n;
                    float before=p.Ease;
                    Check(!p.CanRead);
                    p.Advance(dt);
                    Check(p.Ease>=0 && p.Ease<=1 && Math.Abs(before-p.Ease)<.23f);
                    Check(open ? p.Ease>=before : p.Ease<=before);
                }
                Check(n>=7 && n<fps+10 && p.AtRest && p.CanRead==open && p.Ease==(open ? 1 : 0));
                ++cases;
            }
            p.Opening=true;
            p.Advance(15);
            Check(!p.AtRest && !p.CanRead && p.Ease<.09f);
            p.Advance(dt);
            var old=p.Ease;
            p.Opening=false;
            Check(p.Ease==old);
            p.Advance(dt);
            Check(p.Ease<old && !p.CanRead);
            p.Opening=true;
            for(int i=0; i<fps+12; ++i) p.Advance(dt);
            Check(p.CanRead);
            p.Opening=false;
            Check(!p.CanRead);
            ++cases;
        }
        foreach (int size in new[]{10,15})
        for (int humans=1; humans<size; humans++)
        for (int initial=0; initial<size-humans; initial++)
        for (int total=initial+1; total<=size-humans; total++)
        {
            var lamps=new SeatDisplay();
            lamps.Read(size, humans+initial, initial, 0, 0, initial);
            for (int active=initial; active<total; ++active)
            foreach(int wait in new[]{0,1})
            foreach(int early in new[]{0,1})
            {
                lamps.Read(size, humans+active+early, active, wait, total-initial, total);
                Check(lamps.Humans==humans && lamps.Open==size-humans-total && lamps.Joining==total-active);
            }
            lamps.Read(size, humans+total, total, 0, 0, total);
            Check(lamps.Joining==0 && lamps.Open==size-humans-total);
            lamps.Read(size, humans+1, 1, total-1, 0, total);
            Check(lamps.Humans==humans && lamps.Joining==total-1);
            lamps.Read(size, 1, 0, 0, 0, total);
            Check(lamps.Humans==1 && lamps.Open==size-1);
            ++cases;
        }
        for (int humans=1; humans<=15; ++humans)
        for (int active=0; active<=15-humans; ++active)
        foreach (bool voice in new[]{false,true})
        foreach (bool quiet in new[]{false,true})
        for (int step=0; step<6; ++step)
        {
            string tip=SeatDisplay.VoteTip(active,humans+active,voice,quiet,step);
            bool separate=quiet && active>0 && humans==1;
            Check(tip.Contains("up to 75s")== (separate && step%3==0));
            Check(tip.Contains("Models & voting")==(!quiet && humans==1 && voice && active>=7 && step%3==0));
            Check(tip.Contains("time to talk")== (humans>1 && voice && active>=7 && step%3==0));
            ++cases;
        }
        long nextTip=0;
        for (int slot=0; slot<54; ++slot)
        {
            long expected=slot%3==1 ? -1 : nextTip++;
            Check(SeatDisplay.TipIndex(6500L*slot)==expected);
            Check(SeatDisplay.TipIndex(6500L*slot+6499)==expected);
            ++cases;
        }
        return cases;
    }
}
"@
Add-Type -TypeDefinition ("using System;" + [Environment]::NewLine + $source + $cases)
$count = [CheckPaper]::Run()
Write-Output "Passed $count menu timing, seats and voting tip cases"
