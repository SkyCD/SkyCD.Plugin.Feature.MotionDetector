using System;
using System.IO;

namespace SkyCD.Plugin.Feature.MotionDetector.Exceptions;

internal sealed class Mp4EncoderUnavailableException(Exception? innerException = null)
    : IOException("The bundled MP4 encoder is unavailable.", innerException);
