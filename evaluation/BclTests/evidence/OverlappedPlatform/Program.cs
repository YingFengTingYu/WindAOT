using System;
using System.Threading;
unsafe {
 for(int i=0;i<2;i++) {
  NativeOverlapped ov=default;
  try{Console.WriteLine(ThreadPool.UnsafeQueueNativeOverlapped(i==0?null:&ov));}
  catch(Exception ex){Console.WriteLine(ex.GetType().FullName+":"+ex.Message);}
 }
}
