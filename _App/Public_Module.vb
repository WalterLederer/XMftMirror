Friend Module Public_Module

    Friend Class PublicVars_

        Public Property ErrorCount As Integer = 0
        Public Property UseDryRun As Boolean
        Public Property UseVerify As Boolean
        Public Property UseVSS As Boolean
        Public Property UseNoParallel As Boolean

        Public Property UseRemoteModeAgent As Boolean

    End Class

    Friend Property PublicVars As PublicVars_ = New PublicVars_

End Module
