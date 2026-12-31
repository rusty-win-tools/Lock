pub mod restart {
    include!(r"..\..\..\src\restart.rs");

    impl Id {
        pub fn started(self) -> u64 {
            self.started
        }
    }
}

#[path = r"..\..\..\src\scan.rs"]
pub mod scan;
