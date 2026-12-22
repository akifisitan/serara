return args is ["directory-contract-host"]
    ? Serara.Verification.DirectoryLoadHost.Run()
    : await new Serara.Verification.VerificationRunner().Run(args);
