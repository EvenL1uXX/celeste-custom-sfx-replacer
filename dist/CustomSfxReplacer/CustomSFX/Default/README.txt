这个目录就是默认音效包 Default 的根目录。

往里放音频文件就能替换原版音效，不需要 FMOD Studio 重新打包 .bank。
文件命名跟游戏里触发的 event 路径一一对应，去掉 event:/ 前缀：

  event:/char/madeline/jump  ->  CustomSFX/Default/char/madeline/jump.wav
  event:/char/madeline/jump  ->  CustomSFX/Default/char/madeline/jump.ogg
  event:/char/madeline/jump  ->  CustomSFX/Default/char/madeline/jump.mp3

同名文件夹里放多个音频时，每次触发随机抽一个播放：

  CustomSFX/Default/char/madeline/jump/01.wav
  CustomSFX/Default/char/madeline/jump/02.wav

支持 .wav / .ogg / .mp3，路径不区分大小写。
不知道某个音效的 event 路径？在 Mod Options 里打开「音效探针」，
进游戏触发一次，屏幕左上角会显示最近几条 event:/... 路径。
