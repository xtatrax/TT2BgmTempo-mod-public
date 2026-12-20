using System;
using Xtatrax.BgmSpeed;
class Tests {
 static void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS "+label);}
 static void Main(){
  foreach(int channels in new[]{1,2})foreach(int rate in new[]{22050,44100,48000})foreach(double speed in new[]{1.0,1.5,2.0}){
   int n=rate*3;var input=new float[n*channels];
   for(int i=0;i<n;i++)for(int c=0;c<channels;c++)input[i*channels+c]=(float)(0.5*Math.Sin(2*Math.PI*440*i/rate))*(c==0?1:-1);
   var output=Tempo.Stretch(input,channels,rate,speed);int frames=output.Length/channels;
   Check(frames==(int)Math.Round(n/speed),"duration "+rate+"/"+channels+"/"+speed);
   int crossings=0,start=rate/5,end=frames-rate/5;
   for(int i=start+1;i<end;i++){CheckFinite(output[i*channels]);if(output[(i-1)*channels]<=0&&output[i*channels]>0)crossings++;}
   double hz=crossings*rate/(double)(end-start);
   Check(Math.Abs(hz-440)<6,"pitch "+hz.ToString("F2")+"Hz");
   if(channels==2){double error=0;for(int i=0;i<frames;i++)error=Math.Max(error,Math.Abs(output[i*2]+output[i*2+1]));Check(error<1e-6,"stereo phase");}
  }
  foreach(int n in new[]{0,1,20,100})Check(Tempo.Stretch(new float[n],1,44100,2).Length==(int)Math.Round(n/2.0),"short "+n);
  var silence=Tempo.Stretch(new float[10000],2,44100,1.5);foreach(float f in silence)CheckFinite(f);
  Check(true,"silence finite");
  Throws<ArgumentNullException>(delegate{Tempo.Stretch(null,1,44100,1.5);},"null input");
  foreach(double speed in new[]{double.NaN,double.PositiveInfinity,double.NegativeInfinity,0.5,2.1})
   Throws<ArgumentException>(delegate{Tempo.Stretch(new float[4],1,44100,speed);},"invalid speed "+speed);
  Throws<ArgumentException>(delegate{Tempo.Stretch(new float[4],0,44100,1.5);},"zero channels");
  Throws<ArgumentException>(delegate{Tempo.Stretch(new float[4],1,0,1.5);},"zero rate");
  Throws<ArgumentException>(delegate{Tempo.Stretch(new float[3],2,44100,1.5);},"incomplete frame");
  var one=Tempo.Stretch(new[]{0.25f,-0.5f},2,44100,1.5);
  Check(one.Length==2&&one[0]==0.25f&&one[1]==-0.5f,"single frame preserves samples");
  foreach(int rate in new[]{1,8000,44100,int.MaxValue})foreach(int channels in new[]{1,2,6})
   foreach(int frames in new[]{0,1,2,3,31,32,33,63,64,65,100,127,1024})foreach(double speed in new[]{1.0,1.5,2.0}){
    var data=new float[frames*channels];for(int i=0;i<data.Length;i++)data[i]=(float)(Math.Sin(i*0.37)*0.75);
    var output=Tempo.Stretch(data,channels,rate,speed);
    if(output.Length!=(int)Math.Round(frames/speed)*channels)throw new Exception("boundary length");
    foreach(float value in output){CheckFinite(value);if(Math.Abs(value)>0.750001)throw new Exception("boundary amplitude");}
   }
  Check(true,"short frame and extreme rate boundaries");
  var original=new[]{0.1f,0.2f,0.3f};var copy=Tempo.Stretch(original,1,44100,1);
  copy[0]=1;Check(original[0]==0.1f,"unit speed returns independent buffer");
  Throws<OperationCanceledException>(delegate{Tempo.Stretch(new float[100],1,44100,1,delegate{return true;});},"cancel before allocation");
  int checks=0;
  Throws<OperationCanceledException>(delegate{Tempo.Stretch(new float[44100],1,44100,1.5,delegate{return ++checks==3;});},"cancel during stretch");
  Check(checks==3,"cancellation checked per window");
  TestRenderer();
 }
 static void TestRenderer(){
  var random=new Random(123456);
  foreach(int channels in new[]{1,2,3})foreach(int rate in new[]{825,8000,44100,int.MaxValue})
   foreach(int frames in new[]{0,1,2,3,31,32,33,64,65,127,4097})foreach(double speed in new[]{1.0,1.5,2.0}){
    var input=new float[frames*channels];for(int i=0;i<input.Length;i++)input[i]=(float)(random.NextDouble()*2-1);
    var expected=Tempo.Stretch(input,channels,rate,speed);
    foreach(bool shortPrefix in new[]{false,true}){
     var renderer=new Tempo.Renderer(frames,channels,rate,speed);
     var actual=new float[expected.Length];var staged=new float[input.Length];int filled=0;
     while(renderer.Position<renderer.TotalFrames){
      int count=Math.Min(renderer.TotalFrames-renderer.Position,random.Next(1,frames<128?19:301));
      int required=renderer.RequiredInput(count);
      if(required<0||required>frames)throw new Exception("RequiredInput exceeds original");
      Array.Copy(input,filled*channels,staged,filled*channels,Math.Max(0,required-filled)*channels);filled=Math.Max(filled,required);
      float[] prefix=staged;
      if(shortPrefix){prefix=new float[required*channels];Array.Copy(input,prefix,prefix.Length);}
      var block=new float[count*channels];int position=renderer.Position;
      renderer.Render(prefix,block);
      if(renderer.Position!=position+count)throw new Exception("Renderer position");
      Array.Copy(block,0,actual,position*channels,block.Length);
     }
     SameBits(expected,actual,"partitioned PCM");
     renderer.Render(new float[0],new float[0]);
     if(renderer.RequiredInput(0)!=0)throw new Exception("empty input requirement");
    }
   }
  Check(true,"renderer arbitrary partitions and ready prefixes match one-shot PCM bit for bit");
  var r=new Tempo.Renderer(10000,2,44100,1.5);var signal=new float[20000];
  for(int i=0;i<signal.Length;i++)signal[i]=(float)Math.Sin(i*0.23);
  var first=new float[74];r.Render(signal,first);int before=r.Position;
  Throws<OperationCanceledException>(delegate{r.Render(signal,new float[100],delegate{return true;});},"renderer cancellation before output preserves state");
  Check(r.Position==before,"cancelled renderer position is unchanged");
  var next=new float[100];r.Render(signal,next);var all=Tempo.Stretch(signal,2,44100,1.5);
  var expectedNext=new float[100];Array.Copy(all,before*2,expectedNext,0,100);SameBits(expectedNext,next,"resumed PCM");
  Check(true,"renderer resumes after pre-output cancellation");
  Throws<ArgumentException>(delegate{new Tempo.Renderer(-1,1,44100,1.5);},"renderer rejects negative input frames");
  Throws<ArgumentException>(delegate{new Tempo.Renderer(int.MaxValue,2,44100,1.5);},"renderer rejects input size overflow");
  var bounds=new Tempo.Renderer(100,2,44100,2);
  Throws<ArgumentOutOfRangeException>(delegate{bounds.RequiredInput(51);},"renderer rejects output overrun");
  Throws<ArgumentException>(delegate{bounds.Render(new float[2],new float[2]);},"renderer rejects unread input prefix");
  Throws<ArgumentException>(delegate{bounds.Render(new float[200],new float[3]);},"renderer rejects partial output frame");
  var prefill=new Tempo.Renderer(441000,2,44100,2);
  Check(prefill.RequiredInput(1024)<441000/10,"renderer first block does not require the whole track");
 }
 static void SameBits(float[] expected,float[] actual,string label){
  if(expected.Length!=actual.Length)throw new Exception(label+" length");
  var a=new byte[expected.Length*4];var b=new byte[actual.Length*4];Buffer.BlockCopy(expected,0,a,0,a.Length);Buffer.BlockCopy(actual,0,b,0,b.Length);
  for(int i=0;i<a.Length;i++)if(a[i]!=b[i])throw new Exception(label+" byte "+i);
 }
 static void Throws<T>(Action action,string label)where T:Exception{
  try{action();}catch(T){Check(true,label);return;}throw new Exception("Expected "+typeof(T).Name+": "+label);
 }
 static void CheckFinite(float f){if(float.IsNaN(f)||float.IsInfinity(f))throw new Exception("nonfinite");}
}
